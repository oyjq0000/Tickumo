using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    internal static class FeishuCalMap
    {
        public const string MarkTag = "[刻豆]";
        public const string MarkCountdown = "倒数";
        public const string MarkAdvance = "提前";
        private const string MarkAnnual = "每年";
        private const string MarkHourWidth = "时宽1";
        private const string MarkSync = "同步";
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly Regex Marker = new Regex(
            @"(?:^|\r?\n)\[刻豆\](?<countdown>倒数)?(?:提前(?<advance>[1-9][0-9]?))?(?<annual>每年)?(?<short>时宽1)?(?<synced>同步)?(?=\r?\n|$)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> KnownEventFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "event_id", "organizer_calendar_id", "event_organizer", "app_link", "create_time", "source",
            "summary", "description", "description_rich", "start_time", "end_time", "status", "need_notification",
            "recurrence", "recurring_event_id", "is_exception", "visibility", "free_busy_status", "attendee_ability",
            "color", "vchat", "location", "reminders", "attachments", "event_check_in", "schemas", "attendees", "has_more_attendee"
        };

        internal static bool IsCancelled(Dictionary<string, object> eventData)
        {
            return string.Equals(Json.Str(eventData, "status"), "cancelled", StringComparison.OrdinalIgnoreCase);
        }

        // null means the fields do not identify a viewable event. The caller distinguishes
        // a cancellation from an incomplete/private payload and keeps the latter's prior row.
        // An empty result is a valid event outside the agenda model.
        public static string EventToLine(Dictionary<string, object> ev, TimeZoneInfo zone, DateTime? today = null,
            string priorLine = null)
        {
            if (IsCancelled(ev)) return null;
            string title = (Json.Str(ev, "summary") ?? "").Trim();
            if (title.Length == 0 || title.IndexOfAny(new[] { '\r', '\n' }) >= 0) return null;
            var start = Json.Obj(Json.Val(ev, "start_time"));
            var end = Json.Obj(Json.Val(ev, "end_time"));
            DateTime day, lastDay;
            DateTime startUtc, endUtc;
            bool timed;
            string time = null;
            if (TryDate(Json.Str(start, "date"), out day))
            {
                // Feishu date-only events use an inclusive end date.
                if (!TryDate(Json.Str(end, "date"), out lastDay) || lastDay < day) return null;
                timed = false;
            }
            else
            {
                if (!TryReadUtc(start, out startUtc) || !TryReadUtc(end, out endUtc) || endUtc < startUtc) return null;
                DateTime localStart = TimeZoneInfo.ConvertTimeFromUtc(startUtc, zone);
                DateTime localEnd = TimeZoneInfo.ConvertTimeFromUtc(endUtc, zone);
                day = localStart.Date;
                lastDay = localEnd.Date;
                if (localEnd.TimeOfDay == TimeSpan.Zero && lastDay > day) lastDay = lastDay.AddDays(-1);
                timed = true;
                time = localStart.ToString("HH:mm", Invariant);
            }

            Match mark = Marker.Match(Json.Str(ev, "description") ?? "");
            bool countdown = mark.Groups["countdown"].Success;
            int advance;
            int.TryParse(mark.Groups["advance"].Value, NumberStyles.None, Invariant, out advance);
            if (timed && mark.Groups["short"].Success && time[0] == '0') time = time.Substring(1);
            string rule = (Json.Str(ev, "recurrence") ?? "").Trim();
            bool yearly = rule.Length > 0;
            if ((yearly && (!SimpleAnnual(rule) || lastDay > day || countdown)) || (countdown && lastDay > day)) return "";
            if (yearly && timed && !string.Equals(ICalendarZones.WindowsId(Json.Str(start, "timezone")), zone.Id, StringComparison.OrdinalIgnoreCase))
                return "";

            var item = new AgendaItem { Text = title, Time = time, Date = day, Countdown = countdown, AdvanceDays = advance };
            if (yearly) { item.SolarMonth = day.Month; item.SolarDay = day.Day; }
            else if (lastDay > day) item.EndDate = lastDay;
            string line = AgendaStore.BuildLine(item);
            AgendaItem projected = AgendaStore.ParseLine(line);
            if (projected == null || projected.Text != item.Text || projected.Time != item.Time) return "";

            // An imported future series would otherwise start firing before DTSTART.
            // Keep previously linked local annual rows and newly created Tickumo series.
            DateTime localToday = (today ?? TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)).Date;
            if (yearly && day > localToday && !mark.Groups["annual"].Success && line != priorLine) return "";
            return line;
        }

        public static string LineToEventBody(string canonicalLine, TimeZoneInfo zone, DateTime today)
        {
            AgendaItem item = AgendaStore.ParseLine(canonicalLine);
            if (item == null || item.LocalRule || item.LunarMonth > 0) return null;
            DateTime day = item.Yearly ? NextOccurrence(item.SolarMonth, item.SolarDay, today) : item.Date;
            if (day == DateTime.MinValue) return null;
            DateTime lastDay = item.EndDate > day ? item.EndDate : day;
            var fields = new List<string> { "\"summary\":" + Json.Encode(item.Text), "\"need_notification\":false" };
            string description = DescribeMarker(item);
            fields.Add("\"description\":" + Json.Encode((description.Length > 0 ? description : MarkTag) + MarkSync));
            if (item.Yearly) fields.Add("\"recurrence\":\"FREQ=YEARLY\"");
            if (item.Time == null)
            {
                if (lastDay <= Epoch.Date && !item.Yearly) return null;
                AddDates(fields, day, lastDay);
            }
            else
            {
                long from, boundary;
                if (!TryStart(item, day, zone, 0, out from) || !TryEndOfDay(lastDay, zone, out boundary)) return null;
                long until = lastDay > day ? boundary : Math.Min(from + 3600, boundary);
                if (until <= from || until < 1) return null;
                string iana = FeishuApi.IanaTz(zone.Id);
                AddTimes(fields, from, until, iana, iana);
            }
            string body = "{" + string.Join(",", fields) + "}";
            return EventToLine(Json.Obj(Json.Parse(body)), zone, today) == AgendaStore.BuildLine(item) ? body : null;
        }

        // Only fields with proven local edits are sent. Rich descriptions, attendee data,
        // locations, reminders and the existing recurrence rule are kept on the server.
        // Time conversions or marker changes that cannot be lossless remain separate versions.
        // https://open.feishu.cn/document/server-docs/calendar-v4/calendar-event/patch
        internal static string LineToPatchBody(Dictionary<string, object> source, string priorLine, string proposedLine,
            TimeZoneInfo zone, DateTime today)
        {
            AgendaItem previous = AgendaStore.ParseLine(priorLine);
            AgendaItem next = AgendaStore.ParseLine(proposedLine);
            if (previous == null || next == null || next.LocalRule || next.LunarMonth > 0 || previous.Yearly != next.Yearly
                || DescribeMarker(previous) != DescribeMarker(next) || (previous.Time == null) != (next.Time == null))
                return null;

            var fields = new List<string>();
            if (previous.Text != next.Text) fields.Add("\"summary\":" + Json.Encode(next.Text));
            if (!CalendarReconciler.SameSchedule(previous, next))
            {
                if (previous.Yearly) return null;
                if (previous.Time == null) AddDates(fields, next.Date, next.EndDate > next.Date ? next.EndDate : next.Date);
                else
                {
                    var start = Json.Obj(Json.Val(source, "start_time"));
                    var end = Json.Obj(Json.Val(source, "end_time"));
                    DateTime oldStart, oldEnd;
                    if (!TryReadUtc(start, out oldStart) || !TryReadUtc(end, out oldEnd) || oldEnd <= oldStart) return null;
                    int second = TimeZoneInfo.ConvertTimeFromUtc(oldStart, zone).Second;
                    long from;
                    if (!TryStart(next, next.Date, zone, second, out from)) return null;
                    long until = from + (long)(oldEnd - oldStart).TotalSeconds;
                    if (until < 0) return null;
                    AddTimes(fields, from, until, Json.Str(start, "timezone"), Json.Str(end, "timezone"));
                }
            }
            if (fields.Count == 0) return null;
            fields.Add("\"need_notification\":false");
            string body = "{" + string.Join(",", fields) + "}";
            var projected = new Dictionary<string, object>(source, StringComparer.Ordinal);
            foreach (var field in Json.Obj(Json.Parse(body))) projected[field.Key] = field.Value;
            string actual = EventToLine(projected, zone, today, priorLine);
            // Older phone edits sometimes stripped only the Tickumo marker.
            return actual == proposedLine || (actual != null && actual == CalendarReconciler.WithoutMarker(proposedLine)
                && CalendarReconciler.WithoutMarker(priorLine) != priorLine) ? body : null;
        }

        internal static string Revision(Dictionary<string, object> ev)
        {
            // app_link and API response ordering are presentation details, not revision evidence.
            var parts = new List<string>();
            AppendRevision(parts, ev, true);
            return CalendarSyncState.Fingerprint(parts);
        }

        private static void AppendRevision(List<string> parts, object value, bool root = false)
        {
            var map = Json.Obj(value);
            if (map != null)
            {
                parts.Add("{");
                foreach (var field in map.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (root && field.Key == "app_link") continue;
                    parts.Add(field.Key);
                    AppendRevision(parts, field.Value);
                }
                parts.Add("}");
                return;
            }
            var array = Json.Arr(value);
            if (array != null)
            {
                parts.Add("[");
                foreach (object item in array) AppendRevision(parts, item);
                parts.Add("]");
                return;
            }
            parts.Add(value is string ? Json.Encode((string)value) : Convert.ToString(value, Invariant));
        }

        internal static bool CanDelete(Dictionary<string, object> ev)
        {
            // Deleting a recurring master can also remove independently edited
            // instances. Their absence from an anchored list is not proof there are none.
            if (IsException(ev) || HasValue(Json.Val(ev, "recurrence"))) return false;
            string desc = (Json.Str(ev, "description") ?? "").Trim();
            Match marker = Marker.Match(desc);
            if (desc.Length > 0 && (!marker.Success || marker.Value.Length != desc.Length)) return false;
            if (!DefaultText(ev, "status", "confirmed") || !DefaultText(ev, "visibility", "default")
                || !DefaultText(ev, "free_busy_status", "busy") || !DefaultText(ev, "attendee_ability", "none")) return false;
            object color = Json.Val(ev, "color");
            if (color != null && !object.Equals(color, 0d) && !object.Equals(color, -1d)) return false;
            var video = Json.Obj(Json.Val(ev, "vchat"));
            if (!DefaultText(video, "vc_type", "no_meeting") || !DefaultText(video, "icon_type", "default")
                || (video != null && video.Any(field => field.Key != "vc_type" && field.Key != "icon_type" && HasValue(field.Value)))) return false;
            foreach (string key in new[] { "description_rich", "location", "reminders", "attachments", "event_check_in", "schemas" })
                if (HasValue(Json.Val(ev, key))) return false;
            var attendees = Json.Arr(Json.Val(ev, "attendees"));
            if (object.Equals(Json.Val(ev, "has_more_attendee"), true)
                || (attendees != null && (attendees.Count > 1 || attendees.Any(person => !object.Equals(Json.Val(Json.Obj(person), "is_organizer"), true)))))
                return false;
            return !ev.Any(field => !KnownEventFields.Contains(field.Key) && HasValue(field.Value));
        }

        internal static bool SameDeleteTarget(Dictionary<string, object> listed, Dictionary<string, object> fresh)
        {
            // A resource GET can include read-only fields that the list omits. Both
            // shapes must pass CanDelete, and the identity and schedule must match.
            var first = new List<string>();
            var second = new List<string>();
            foreach (string field in new[] { "event_id", "organizer_calendar_id", "summary", "description", "start_time", "end_time" })
            {
                AppendRevision(first, Json.Val(listed, field));
                AppendRevision(second, Json.Val(fresh, field));
            }
            return first.SequenceEqual(second);
        }

        internal static bool SamePatchSource(Dictionary<string, object> listed, Dictionary<string, object> fresh)
        {
            // The detail endpoint may include fields that the list omits.
            // Require agreement on the overlapping revision used for reconciliation.
            var projected = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (string key in listed.Keys)
            {
                if (key == "app_link") continue;
                object value;
                if (!fresh.TryGetValue(key, out value)) return false;
                projected.Add(key, value);
            }
            return Revision(listed) == Revision(projected);
        }

        private static bool DefaultText(Dictionary<string, object> ev, string field, string expected)
        {
            object value = Json.Val(ev, field);
            return !HasValue(value) || object.Equals(value, expected);
        }

        private static bool HasValue(object value)
        {
            if (value == null) return false;
            var text = value as string;
            if (text != null) return !string.IsNullOrWhiteSpace(text);
            var array = Json.Arr(value);
            if (array != null) return array.Count > 0;
            var map = Json.Obj(value);
            return map == null || map.Count > 0;
        }

        internal static bool HasOwnershipMarker(Dictionary<string, object> ev, string calendarId)
        {
            string description = (Json.Str(ev, "description") ?? "").Trim();
            Match marker = Marker.Match(description);
            return Json.Str(ev, "organizer_calendar_id") == calendarId && !IsException(ev)
                && description.Length > MarkTag.Length && marker.Success && marker.Value == description;
        }

        internal static bool LikelyLegacyShortSpan(Dictionary<string, object> ev, string prior, string current)
        {
            AgendaItem old = AgendaStore.ParseLine(prior), observed = AgendaStore.ParseLine(current);
            if (old == null || observed == null || !old.IsMultiDay || old.Time == null || observed.Time == null
                || observed.Yearly || (observed.IsMultiDay ? observed.EndDate : observed.Date) >= old.EndDate
                || old.Date != observed.Date || old.Time.TrimStart('0') != observed.Time.TrimStart('0') || old.Text != observed.Text) return false;
            string desc = (Json.Str(ev, "description") ?? "").Trim();
            if (Marker.Matches(desc).Cast<Match>().Any(marker => marker.Groups["synced"].Success)) return false;
            DateTime start, end;
            return TryReadUtc(Json.Obj(Json.Val(ev, "start_time")), out start) && TryReadUtc(Json.Obj(Json.Val(ev, "end_time")), out end)
                && end - start == TimeSpan.FromHours(1);
        }

        internal static bool IsException(Dictionary<string, object> ev)
        {
            return object.Equals(Json.Val(ev, "is_exception"), true) || !string.IsNullOrEmpty(Json.Str(ev, "recurring_event_id"));
        }

        public static string DescribeMarker(AgendaItem item)
        {
            if (item == null) return "";
            var sb = new StringBuilder(MarkTag);
            if (item.Countdown) sb.Append(MarkCountdown);
            if (item.AdvanceDays > 0) sb.Append(MarkAdvance).Append(item.AdvanceDays.ToString(Invariant));
            if (item.Yearly) sb.Append(MarkAnnual);
            if (item.Time != null && item.Time.Length == 4) sb.Append(MarkHourWidth);
            return sb.Length > MarkTag.Length ? sb.ToString() : "";
        }

        public static DateTime NextOccurrence(int month, int day, DateTime today)
        {
            DateTime occurrence;
            return AgendaStore.TryNextSolarOccurrence(today.Date, month, day, out occurrence) ? occurrence : DateTime.MinValue;
        }

        private static bool SimpleAnnual(string rule)
        {
            if (rule.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)) rule = rule.Substring("RRULE:".Length);
            string[] parts = rule.ToUpperInvariant().Split(';');
            return parts.Length == 1 ? parts[0] == "FREQ=YEARLY" :
                parts.Length == 2 && parts.Contains("FREQ=YEARLY") && parts.Contains("INTERVAL=1");
        }

        private static void AddDates(List<string> fields, DateTime begin, DateTime end)
        {
            fields.Add("\"start_time\":{\"date\":" + Json.Encode(AgendaStore.ItDate(begin)) + "}");
            fields.Add("\"end_time\":{\"date\":" + Json.Encode(AgendaStore.ItDate(end)) + "}");
        }

        private static void AddTimes(List<string> fields, long begin, long end, string startZone, string endZone)
        {
            fields.Add("\"start_time\":" + TimeValue(begin, startZone));
            fields.Add("\"end_time\":" + TimeValue(end, endZone));
        }

        private static string TimeValue(long stamp, string zone)
        {
            return "{\"timestamp\":" + Json.Encode(stamp.ToString(Invariant))
                + (string.IsNullOrEmpty(zone) ? "" : ",\"timezone\":" + Json.Encode(zone)) + "}";
        }

        private static bool TryDate(string text, out DateTime date)
        {
            return DateTime.TryParseExact(text, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out date);
        }

        internal static DateTime? AbsoluteStart(Dictionary<string, object> ev)
        {
            var start = Json.Obj(Json.Val(ev, "start_time"));
            DateTime day, utc;
            if (TryDate(Json.Str(start, "date"), out day)) return null;
            return TryReadUtc(start, out utc) ? utc : (DateTime?)null;
        }

        private static bool TryReadUtc(Dictionary<string, object> time, out DateTime utc)
        {
            utc = default(DateTime);
            long stamp;
            object raw = Json.Val(time, "timestamp");
            if (!long.TryParse(Convert.ToString(raw, Invariant), NumberStyles.Integer, Invariant, out stamp)
                || stamp < -62135596800L || stamp > 253402300799L) return false;
            utc = Epoch.AddTicks(stamp * TimeSpan.TicksPerSecond);
            return true;
        }

        private static bool TryStart(AgendaItem item, DateTime day, TimeZoneInfo zone, int second, out long stamp)
        {
            stamp = 0;
            DateTime clock;
            return DateTime.TryParseExact(item.Time, new[] { "H:mm", "HH:mm" }, Invariant, DateTimeStyles.None, out clock)
                && TryUnix(day.Add(clock.TimeOfDay).AddSeconds(second), zone, out stamp);
        }

        private static bool TryEndOfDay(DateTime day, TimeZoneInfo zone, out long stamp)
        {
            // Midnight at the start of the following day is the exclusive end.
            // In zones that skip midnight use the last representable time on the target day.
            stamp = 0;
            return (day < DateTime.MaxValue.Date && TryUnix(day.AddDays(1), zone, out stamp))
                || TryUnix(day.AddHours(23).AddMinutes(59).AddSeconds(59), zone, out stamp);
        }

        internal static bool TryUnix(DateTime local, TimeZoneInfo zone, out long stamp)
        {
            stamp = 0;
            DateTime wall = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall)) return false;
            DateTime utc;
            if (zone.IsAmbiguousTime(wall))
            {
                TimeSpan[] choices = zone.GetAmbiguousTimeOffsets(wall);
                TimeSpan first = choices[0] > choices[1] ? choices[0] : choices[1];
                utc = wall - first; // earlier UTC instant on a repeated wall hour
            }
            else utc = TimeZoneInfo.ConvertTimeToUtc(wall, zone);
            stamp = (utc.Ticks - Epoch.Ticks) / TimeSpan.TicksPerSecond;
            return true;
        }
    }
}
