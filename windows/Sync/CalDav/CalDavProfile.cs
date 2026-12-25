using System;
using System.Collections.Generic;
using System.IO;

namespace ChinaClock
{
    internal sealed class CalDavProfile
    {
        internal const string ICloudEndpoint = "https://caldav.icloud.com/";
        internal static readonly CalDavProfile Empty = new CalDavProfile("", "", "", "", "", "");

        public readonly string Endpoint;
        public readonly string Account;
        public readonly string PasswordEnc;
        public readonly string SubscriptionUrl;
        public readonly string WriteUrl;
        public readonly string WriteZoneId;

        public CalDavProfile(string endpoint, string account, string passwordEnc,
            string subscriptionUrl, string writeUrl, string writeZoneId)
        {
            Endpoint = endpoint;
            Account = account;
            PasswordEnc = passwordEnc;
            SubscriptionUrl = subscriptionUrl;
            WriteUrl = writeUrl;
            WriteZoneId = writeZoneId;
        }

        public bool IsConfigured { get { return Endpoint.Length > 0 && Account.Length > 0 && PasswordEnc.Length > 0; } }
        public bool HasSubscription { get { return IsConfigured && SubscriptionUrl.Length > 0; } }
        public bool Writes { get { return IsConfigured && WriteUrl.Length > 0 && WriteZoneId.Length > 0; } }

        public bool SameAs(CalDavProfile other)
        {
            return Endpoint == other.Endpoint && Account == other.Account && PasswordEnc == other.PasswordEnc
                && SubscriptionUrl == other.SubscriptionUrl && WriteUrl == other.WriteUrl && WriteZoneId == other.WriteZoneId;
        }

        public string Binding(string url)
        {
            return CalendarSyncState.Fingerprint(new[] { Account, url });
        }

        public string StatePath
        {
            get
            {
                return Path.Combine(AgendaStore.DataDir,
                    "caldav-calendar-state-" + Binding(WriteUrl).Substring(0, 16) + ".txt");
            }
        }

        internal static CalDavProfile Load(Dictionary<string, string> fields)
        {
            return new CalDavProfile(Value(fields, "CalDavEndpoint"), Value(fields, "CalDavAccount"),
                Value(fields, "CalDavPasswordEnc"), Value(fields, "CalDavSubscription"),
                Value(fields, "CalDavWriteCalendar"), Value(fields, "CalDavWriteZone"));
        }

        private static string Value(Dictionary<string, string> fields, string key)
        {
            string value;
            return fields.TryGetValue(key, out value) ? value : "";
        }

        internal void AddSettings(List<string> lines)
        {
            if (!IsConfigured) return;
            lines.Add("CalDavEndpoint=" + Endpoint);
            lines.Add("CalDavAccount=" + Account);
            lines.Add("CalDavPasswordEnc=" + PasswordEnc);
            lines.Add("CalDavSubscription=" + SubscriptionUrl);
            lines.Add("CalDavWriteCalendar=" + WriteUrl);
            lines.Add("CalDavWriteZone=" + WriteZoneId);
        }
    }
}
