using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DS3ConnectionInfo
{
    internal static class ConnectionLog
    {
        private sealed class Session
        {
            internal readonly DateTime Start;
            internal readonly Dictionary<string, string> Values = new Dictionary<string, string>();
            internal readonly HashSet<string> Addresses = new HashSet<string>();
            internal DateTime WrittenDay;
            internal bool Open = true;
            internal Session(DateTime start) { Start = start; }
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<ulong, Session> Sessions = new Dictionary<ulong, Session>();
        private static readonly bool Enabled = Environment.GetEnvironmentVariable("DS3_CONNECTION_LOG") != "0";
        private static readonly bool FullAddress = Environment.GetEnvironmentVariable("DS3_LOG_FULL_IP") != "0";
        private static readonly string Fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DS3ConnectionInfo");
        private static readonly string Preferred = GetPreferredRoot();
        private static bool useFallback;
        private static DateTime retryAfter;
        private const string Separator = "============================================================";

        private static string GetPreferredRoot()
        {
            const string prefix = "--log-root=";
            string arg = Environment.GetCommandLineArgs().Skip(1).LastOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal));
            if (arg != null && Path.IsPathRooted(arg.Substring(prefix.Length))) return arg.Substring(prefix.Length);
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private static string Time(DateTime now) => now.ToString("yyyy-MM-dd -- HH:mm:ss", CultureInfo.InvariantCulture);
        private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
        private static string Clean(string value) => value == null ? null : value.Replace("\r", " ").Replace("\n", " ").Trim();

        private static bool Append(string block, DateTime now)
        {
            if (!Enabled || now < retryAfter) return false;
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    string root = useFallback ? Fallback : Preferred;
                    string dir = Path.Combine(root, "connection_log", now.ToString("yy.MM", CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, now.ToString("MM.dd", CultureInfo.InvariantCulture) + ".txt"), block + Environment.NewLine, new UTF8Encoding(false));
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException || ex is NotSupportedException)
                {
                    if (!useFallback) { useFallback = true; continue; }
                    retryAfter = now.AddMinutes(1);
                    Trace.TraceWarning("Connection log unavailable; will retry.");
                    return false;
                }
            }
            return false;
        }

        private static void Add(Dictionary<string, string> fields, string name, string value)
        {
            value = Clean(value);
            if (!string.IsNullOrWhiteSpace(value) && value != "…" && value != "..." && value != "—" && value != "?" && value != "[unknown]")
                fields[name] = value;
        }

        private static void Add(Dictionary<string, string> fields, string name, int? value)
        {
            if (value.HasValue && value.Value >= 0) Add(fields, name, value.Value.ToString(CultureInfo.InvariantCulture));
        }

        private static string Address(string address)
        {
            if (FullAddress) return address;
            int dot = address.LastIndexOf('.');
            return dot >= 0 ? address.Substring(0, dot + 1) + "x" : "[masked]";
        }

        private static bool Write(ulong id, Session session, DateTime now, string title, Dictionary<string, string> fields, bool force = false)
        {
            bool first = session.WrittenDay != now.Date;
            var changed = fields.Where(pair => first || !session.Values.ContainsKey(pair.Key) || session.Values[pair.Key] != pair.Value).ToList();
            if (!first && !force && changed.Count == 0) return true;
            var text = new StringBuilder();
            text.AppendLine("[" + Time(now) + "] " + (first ? (session.Start.Date == now.Date ? "联机记录" : "联机会话续记") : title));
            text.AppendLine(Separator);
            text.AppendLine("会话开始：" + Time(session.Start));
            text.AppendLine("Steam ID：" + Id(id));
            if (first) text.AppendLine("Steam链接：https://steamcommunity.com/profiles/" + Id(id));
            // Include previously known fields on the first block of a new day.
            if (first)
                foreach (var pair in session.Values)
                    if (!fields.ContainsKey(pair.Key)) text.AppendLine(pair.Key + "：" + pair.Value);
            foreach (var pair in changed) text.AppendLine(pair.Key + "：" + pair.Value);
            text.AppendLine(Separator);
            if (!Append(text.ToString(), now)) return false;
            foreach (var pair in fields) session.Values[pair.Key] = pair.Value;
            session.WrittenDay = now.Date;
            return true;
        }

        internal static void Observe(Player player)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                ulong id = player.SteamId64;
                Session session;
                if (!Sessions.TryGetValue(id, out session) || !session.Open)
                    Sessions[id] = session = new Session(now);

                var fields = new Dictionary<string, string>();
                Add(fields, "Steam昵称", player.SteamName);
                Add(fields, "连接状态", player.LogConnectionState == "active" ? "已连接" : player.LogConnectionState == "connecting" ? "连接中" : null);
                Add(fields, "连接方式", player.LogUsingRelay ? "Steam中继" : string.IsNullOrEmpty(player.LogRemoteAddress) ? null : "直连");
                string address = player.LogRemoteAddress;
                if (!string.IsNullOrEmpty(address))
                {
                    if (!session.Addresses.Contains(address)) Add(fields, "新增连接IP", Address(address));
                }
                Add(fields, "地区", player.Region);
                if (!string.IsNullOrEmpty(player.CharSlot))
                {
                    Add(fields, "玩家编号", player.CharSlot);
                    Add(fields, "游戏内角色名", player.CharName);
                    if (player.TeamId >= 0)
                    {
                        Add(fields, "阵营ID", player.TeamId);
                        Add(fields, "阵营", player.TeamName);
                    }
                    Add(fields, "等级", player.Level);
                    Add(fields, "生命力", player.Vigor);
                    Add(fields, "集中力", player.Attunement);
                    Add(fields, "持久力", player.Endurance);
                    Add(fields, "力量", player.Strength);
                    Add(fields, "敏捷", player.Dexterity);
                    Add(fields, "智力", player.Intelligence);
                    Add(fields, "信仰", player.Faith);
                    if (!session.Values.ContainsKey("生命值")) Add(fields, "生命值", player.Health);
                }
                if (!session.Values.ContainsKey("延迟") && player.Ping >= 0 && !double.IsInfinity(player.Ping))
                    Add(fields, "延迟", player.Ping.ToString("0.0", CultureInfo.InvariantCulture) + " ms");
                Add(fields, "家庭共享", player.SharedGame);
                if (player.LicenseOwnerSteamId.HasValue && player.LicenseOwnerSteamId.Value != player.SteamId64)
                {
                    string owner = Id(player.LicenseOwnerSteamId.Value);
                    Add(fields, "共享账号主Steam ID", owner);
                    Add(fields, "共享账号主Steam链接", "https://steamcommunity.com/profiles/" + owner);
                }
                Add(fields, "魂3游戏时长", player.DS3Hours);
                if (Write(id, session, now, "玩家信息更新", fields) && !string.IsNullOrEmpty(address))
                    session.Addresses.Add(address);
            }
        }

        internal static void Depart(ulong id)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                Session session;
                if (!Sessions.TryGetValue(id, out session) || !session.Open) return;
                var now = DateTime.Now;
                var fields = new Dictionary<string, string>();
                Add(fields, "连接状态", "已离开");
                if (session.Addresses.Count > 0)
                    Add(fields, "本次会话出现过的IP", string.Join("、", session.Addresses.Select(Address)));
                Write(id, session, now, "玩家离开", fields, true);
                session.Open = false;
            }
        }

        internal static void ApiResult(ulong id, string hours)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                Session session;
                if (!Sessions.TryGetValue(id, out session)) return;
                var fields = new Dictionary<string, string>();
                Add(fields, "魂3游戏时长", hours);
                if (fields.Count > 0) Write(id, session, DateTime.Now, "Steam信息补录", fields);
            }
        }
    }
}
