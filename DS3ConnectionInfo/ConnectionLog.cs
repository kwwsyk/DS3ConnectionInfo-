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
        private sealed class Period
        {
            internal DateTime Start;
            internal string World;
        }
        private sealed class Record
        {
            internal ulong Id;
            internal Period Period;
            internal DateTime Start;
            internal DateTime? Connected, Joined, End;
            internal bool Pending, Interrupted;
            internal string Name, Hours, Slot, Character, Team, Stats, Health;
            internal ulong? Owner;
            internal readonly HashSet<string> Modes = new HashSet<string>();
            internal double Ping = -1;
        }
        private static readonly object Gate = new object();
        private static readonly List<Record> Records = new List<Record>();
        private static readonly Dictionary<ulong, Record> Active = new Dictionary<ulong, Record>();
        private static readonly Dictionary<string, string> Prefixes = new Dictionary<string, string>();
        private static readonly bool Enabled = Environment.GetEnvironmentVariable("DS3_CONNECTION_LOG") != "0";
        private static readonly string Fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DS3ConnectionInfo");
        private static readonly string Preferred = GetPreferredRoot();
        private static Period current;
        private static bool joining, dirty, useFallback;
        private static DateTime lastSave, retryAfter;
        private static DateTime day = DateTime.Today;
        private static readonly HashSet<DateTime> Days = new HashSet<DateTime>();

        private static string GetPreferredRoot()
        {
            const string prefix = "--log-root=";
            string arg = Environment.GetCommandLineArgs().Skip(1).LastOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal));
            return arg != null && Path.IsPathRooted(arg.Substring(prefix.Length)) ? arg.Substring(prefix.Length) : AppDomain.CurrentDomain.BaseDirectory;
        }
        private static string Time(DateTime t) => t.ToString("yyyy-MM-dd -- HH:mm:ss", CultureInfo.InvariantCulture);
        private static string Clock(DateTime? t) => t.HasValue ? Time(t.Value) : "未观察到";
        private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
        private static string Valid(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s == "…" || s == "..." || s == "—" || s == "?" || s == "[unknown]") return null;
            return s.Replace("\r", " ").Replace("\n", " ").Trim();
        }
        private static void Set(ref string field, string value)
        {
            value = Valid(value);
            if (value != null && value != field) { field = value; dirty = true; }
        }
        private static Period NewPeriod(string world, DateTime now) => new Period { World = world, Start = now };

        // Called before polling connections. Commit transitions after the current poll.
        private static DS3Interop.NetStatus? sampled;
        internal static void SampleWorld()
        {
            if (!Enabled) return;
            lock (Gate)
            {
                sampled = null;
                try { sampled = DS3Interop.GetNetworkState(); } catch (Exception) { }
                var now = DateTime.Now;
                if (current == null) current = NewPeriod("未知", now);
                if (sampled == DS3Interop.NetStatus.TryJoinSession) joining = true;
            }
        }
        internal static void EndPoll()
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                string world = null;
                if (sampled == DS3Interop.NetStatus.Client) world = "他人世界";
                else if (sampled == DS3Interop.NetStatus.Host || sampled == DS3Interop.NetStatus.None) world = "自己世界";
                if (world != null && current.World != world)
                {
                    var previous = current;
                    current = NewPeriod(world, now);
                    foreach (var r in Active.Values)
                    {
                        if (r.Period == previous && (previous.World == "未知" ||
                            (world == "他人世界" && r.Pending)))
                        {
                            r.Period = current;
                            r.Pending = false;
                        }
                    }
                    joining = false;
                    dirty = true;
                }
                if (sampled == DS3Interop.NetStatus.FailJoinSession || sampled == DS3Interop.NetStatus.Host ||
                    sampled == DS3Interop.NetStatus.Client)
                {
                    joining = false;
                    foreach (var r in Active.Values) r.Pending = false;
                }
                if (day != now.Date) { day = now.Date; dirty = true; }
                if (dirty && now - lastSave >= TimeSpan.FromSeconds(5)) Save(now);
            }
        }
        internal static void Observe(Player player)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                if (current == null) current = NewPeriod("未知", now);
                Record r;
                if (!Active.TryGetValue(player.SteamId64, out r))
                {
                    r = new Record { Id = player.SteamId64, Start = now, Period = current,
                        Pending = joining || (current.World != "他人世界" && sampled == DS3Interop.NetStatus.Client) };
                    Records.Add(r);
                    Active.Add(r.Id, r);
                    dirty = true;
                }
                Set(ref r.Name, player.SteamName);
                Set(ref r.Hours, player.DS3Hours);
                if (player.LicenseOwnerSteamId.HasValue && r.Owner != player.LicenseOwnerSteamId)
                { r.Owner = player.LicenseOwnerSteamId; dirty = true; }
                if (player.LogConnectionState == "active" && !r.Connected.HasValue)
                { r.Connected = now; dirty = true; }
                if (player.LogUsingRelay && r.Modes.Add("Steam中继")) dirty = true;
                else if (!player.LogUsingRelay && !string.IsNullOrEmpty(player.LogRemoteAddress) && r.Modes.Add("直连")) dirty = true;
                if (r.Ping < 0 && player.Ping >= 0 && !double.IsInfinity(player.Ping))
                { r.Ping = player.Ping; dirty = true; }
                if (!string.IsNullOrEmpty(player.CharSlot))
                {
                    if (!r.Joined.HasValue) { r.Joined = now; dirty = true; }
                    Set(ref r.Slot, player.CharSlot);
                    Set(ref r.Character, player.CharName);
                    if (player.TeamId >= 0) Set(ref r.Team, player.TeamId + "（" + player.TeamName + "）");
                    if (player.Attributes != null)
                    {
                        var a = player.Attributes;
                        Set(ref r.Stats, $"等级{a.Level} / 生命{a.Vigor} / 集中{a.Attunement} / 持久{a.Endurance} / 体力未知 / 力量{a.Strength} / 敏捷{a.Dexterity} / 智力{a.Intelligence} / 信仰{a.Faith} / 幸运未知");
                        if (r.Health == null) Set(ref r.Health, player.Health);
                    }
                }
            }
        }
        internal static void Depart(ulong id)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                Record r;
                if (!Active.TryGetValue(id, out r)) return;
                r.End = DateTime.Now;
                r.Pending = false;
                Active.Remove(id);
                dirty = true;
            }
        }
        internal static void ApiResult(ulong id, string hours)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                // Playtime belongs to the account, not a specific connection.
                foreach (var r in Records.Where(x => x.Id == id && (!x.End.HasValue || DateTime.Now - x.End.Value < TimeSpan.FromMinutes(1))))
                    Set(ref r.Hours, hours);
            }
        }
        private static void Field(StringBuilder b, string key, string value)
        { if (Valid(value) != null) b.AppendLine(key + "：" + value); }
        private static string Render(DateTime date)
        {
            var b = new StringBuilder();
            foreach (var group in Records.Where(r => r.Start.Date <= date && (!r.End.HasValue || r.End.Value.Date >= date))
                .GroupBy(r => r.Period).OrderBy(g => g.Key.Start))
            {
                b.AppendLine("======【" + Time(group.Key.Start) + "】【处于：" + group.Key.World + "】======");
                foreach (var account in group.GroupBy(r => r.Id).OrderBy(g => g.Min(r => r.Start)))
                {
                    var attempts = account.OrderBy(r => r.Start).ToList();
                    var latest = attempts.Last();
                    b.AppendLine("------------------------------------------------------------");
                    Field(b, "Steam ID", Id(account.Key));
                    Field(b, "Steam链接", "https://steamcommunity.com/profiles/" + Id(account.Key));
                    Field(b, "Steam昵称", attempts.LastOrDefault(r => r.Name != null)?.Name);
                    Field(b, "魂3游戏时长", attempts.LastOrDefault(r => r.Hours != null)?.Hours ?? "未知");
                    b.AppendLine("【联机事件】（共" + attempts.Count + "次连接）");
                    for (int i = 0; i < attempts.Count; i++)
                    {
                        var r = attempts[i];
                        b.AppendLine("第" + (i + 1) + "次");
                        Field(b, "连接尝试", Time(r.Start));
                        Field(b, "连接成功", Clock(r.Connected));
                        Field(b, "加入世界", Clock(r.Joined));
                        Field(b, "离开连接", r.Interrupted ? "记录结束，实际断开未知" : r.End.HasValue ? Clock(r.End) : "尚未断开");
                        Field(b, "连接结果", r.Joined.HasValue ? "已加载角色" : r.Connected.HasValue ? "已连接，未取得局内信息" : r.End.HasValue ? "未观察到连接成功" : "连接中");
                        Field(b, "家庭共享", r.Owner.HasValue ? r.Owner.Value == r.Id ? "否" : "是" : "未知");
                        if (r.Owner.HasValue && r.Owner.Value != r.Id)
                            Field(b, "共享账号主Steam ID", Id(r.Owner.Value));
                        b.AppendLine("【局内信息】：" + (r.Joined.HasValue ? "有" : "无"));
                        Field(b, "玩家编号", r.Slot);
                        Field(b, "角色名称", r.Character);
                        Field(b, "阵营", r.Team);
                        Field(b, "等级与加点", r.Stats);
                        Field(b, "生命值", r.Health);
                        b.AppendLine("【网络信息】");
                        Field(b, "连接方式", string.Join("、", r.Modes));
                        if (r.Ping >= 0) Field(b, "首次有效延迟", r.Ping.ToString("0.0", CultureInfo.InvariantCulture) + " ms");
                    }
                    b.AppendLine();
                }
            }
            return b.ToString();
        }
        private static void Save(DateTime now)
        {
            if (now < retryAfter) return;
            Days.Add(now.Date);
            foreach (var r in Records) Days.Add(r.Start.Date);
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    foreach (var date in Days.OrderBy(d => d))
                    {
                        var body = Render(date);
                        if (body.Length == 0) continue;
                        string root = useFallback ? Fallback : Preferred;
                        string dir = Path.Combine(root, "connection_log", date.ToString("yy.MM", CultureInfo.InvariantCulture));
                        Directory.CreateDirectory(dir);
                        string path = Path.Combine(dir, date.ToString("MM.dd", CultureInfo.InvariantCulture) + ".txt");
                        string prefix;
                        if (!Prefixes.TryGetValue(path, out prefix))
                        {
                            prefix = File.Exists(path) ? File.ReadAllText(path) + Environment.NewLine : "";
                            Prefixes[path] = prefix;
                        }
                        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(temp, prefix + body, new UTF8Encoding(false));
                            if (File.Exists(path)) File.Replace(temp, path, null);
                            else File.Move(temp, path);
                        }
                        finally { if (File.Exists(temp)) File.Delete(temp); }
                    }
                    lastSave = now; dirty = false; return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is ArgumentException || ex is NotSupportedException)
                {
                    if (!useFallback) { useFallback = true; continue; }
                    retryAfter = now.AddMinutes(1);
                    Trace.TraceWarning("Connection log unavailable; will retry.");
                }
            }
        }
        internal static void Finish()
        {
            if (!Enabled) return;
            lock (Gate)
            {
                foreach (var r in Active.Values) { r.End = DateTime.Now; r.Interrupted = true; }
                Active.Clear();
                if (Records.Count > 0) Save(DateTime.Now);
            }
        }
    }
}
