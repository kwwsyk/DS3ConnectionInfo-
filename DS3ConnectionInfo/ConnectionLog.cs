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
            internal bool Pending, Interrupted, Missing;
            internal Player Source;
            internal DateTime? LeftWorld, Reappeared;
            internal bool WorldGap, Continuation;
            internal int GapCount;
            internal DateTime? TransportStart;
            internal ETWPingMonitor.LogPingStats PingStats;
            internal string Name, Hours, Slot, Character, Team, Stats, Health;
            internal ulong? Owner;
            internal readonly HashSet<string> Modes = new HashSet<string>();
        }
        private static readonly object Gate = new object();
        private static readonly List<Record> Records = new List<Record>();
        private static readonly Dictionary<ulong, Record> Active = new Dictionary<ulong, Record>();
        private static readonly Dictionary<string, string> LastBodies = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> Prefixes = new Dictionary<string, string>();
        private static readonly bool Enabled = Environment.GetEnvironmentVariable("DS3_CONNECTION_LOG") != "0";
        private static readonly string Fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DS3ConnectionInfo");
        private static readonly string Preferred = GetPreferredRoot();
        private static Period current;
        private static bool joining, dirty, urgent, useFallback, finished;
        private static int nonePolls;
        private static readonly bool FullAddress = IsIpLoggingEnabled(Environment.GetEnvironmentVariable("DS3_LOG_FULL_IP"));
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

        // Sample before connection polling, resolve incoming-world transition after it.
        private static DS3Interop.NetStatus? sampled;
        internal static void SampleWorld(DS3Interop.NetStatus? status)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                sampled = status;
                var now = DateTime.Now;
                if (current == null) current = NewPeriod("未知", now);
                if (sampled == DS3Interop.NetStatus.None) nonePolls++; else nonePolls = 0;
                if (sampled == DS3Interop.NetStatus.TryJoinSession ||
                    (sampled == DS3Interop.NetStatus.Client && current.World != "他人世界"))
                {
                    joining = true;
                    // A match can create connections before TryJoinSession is observed.
                    foreach (var r in Active.Values)
                        if (r.Period == current && !r.Joined.HasValue && !r.Missing) r.Pending = true;
                }
                bool own = sampled == DS3Interop.NetStatus.Host ||
                    (nonePolls >= 2 && !joining && !DS3Interop.InLoadingScreen());
                if (own && current.World != "自己世界")
                {
                    var previous = current;
                    current = NewPeriod("自己世界", now);
                    foreach (var r in Active.Values.Where(r => r.Period == previous))
                    {
                        if (previous.World == "未知") r.Period = current;
                        else { r.LeftWorld = now; r.Pending = false; }
                    }
                    dirty = urgent = true;
                }
            }
        }
        internal static void EndPoll()
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                if (sampled == DS3Interop.NetStatus.Client && current.World != "他人世界")
                {
                    var previous = current;
                    current = NewPeriod("他人世界", now);
                    foreach (var r in Active.Values.Where(r => r.Period == previous))
                    {
                        if (!r.Missing && (previous.World == "未知" || r.Pending))
                        { r.Period = current; r.Pending = false; }
                        else { r.LeftWorld = now; r.Pending = false; }
                    }
                    dirty = urgent = true;
                }
                if (sampled == DS3Interop.NetStatus.FailJoinSession ||
                    sampled == DS3Interop.NetStatus.Host || sampled == DS3Interop.NetStatus.Client)
                {
                    joining = false;
                    foreach (var r in Active.Values) r.Pending = false;
                }
                if (day != now.Date) { day = now.Date; dirty = urgent = true; }
                if (dirty && (urgent || now - lastSave >= TimeSpan.FromSeconds(5))) Save(now);
            }
        }
        internal static void NetworkChanged()
        {
            if (!Enabled) return;
            lock (Gate) { if (!finished) dirty = true; }
        }
        private static void CapturePing(Record r)
        {
            var ping = r.Source.LogPingStats();
            if (ping.Count != r.PingStats.Count || ping.Sum != r.PingStats.Sum)
            { r.PingStats = ping; dirty = true; }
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
                        Pending = joining || (current.World != "他人世界" && sampled == DS3Interop.NetStatus.Client), Source = player };
                    Records.Add(r);
                    Active.Add(r.Id, r);
                    dirty = urgent = true;
                }
                bool recovered = r.Missing && !player.LogMissing;
                r.Missing = player.LogMissing;
                if (r.Missing) return;
                if (recovered) { r.GapCount++; dirty = true; }
                if (r.LeftWorld.HasValue && r.Period != current)
                {
                    // Do not overwrite the previous world's character with a residual slot.
                    // Only a missing character followed by two valid observations in a stable
                    // new world is accepted as a new participation on the same transport.
                    if (string.IsNullOrEmpty(player.CharSlot))
                    {
                        r.WorldGap = true;
                        r.Reappeared = null;
                    }
                    else if (r.WorldGap && !joining &&
                        (sampled == DS3Interop.NetStatus.Host || sampled == DS3Interop.NetStatus.Client))
                    {
                        if (!r.Reappeared.HasValue) r.Reappeared = now;
                        else
                        {
                            var next = new Record { Id = r.Id, Period = current, Start = r.Reappeared.Value,
                                TransportStart = r.TransportStart ?? r.Start, Connected = r.Connected,
                                Joined = r.Reappeared, Continuation = true, Source = player };
                            Records.Add(next);
                            Active[r.Id] = r = next;
                            dirty = urgent = true;
                        }
                    }
                }
                Set(ref r.Name, player.SteamName);
                Set(ref r.Hours, player.DS3Hours);
                if (player.LicenseOwnerSteamId.HasValue && r.Owner != player.LicenseOwnerSteamId)
                { r.Owner = player.LicenseOwnerSteamId; dirty = true; }
                if (player.LogConnectionState == "active" && !r.Connected.HasValue)
                { r.Connected = now; dirty = urgent = true; }
                if (player.LogUsingRelay && r.Modes.Add("Steam中继")) dirty = true;
                else if (!player.LogUsingRelay && !string.IsNullOrEmpty(player.LogRemoteAddress) && r.Modes.Add("直连")) dirty = true;
                CapturePing(r);
                if (!r.LeftWorld.HasValue && !string.IsNullOrEmpty(player.CharSlot))
                {
                    if (!r.Joined.HasValue) { r.Joined = now; dirty = urgent = true; }
                    Set(ref r.Slot, player.CharSlot);
                    Set(ref r.Character, player.CharName);
                    if (player.TeamId >= 0) Set(ref r.Team, player.TeamId + "（" + player.TeamName + "）");
                    if (player.Attributes != null)
                    {
                        var a = player.Attributes;
                        Set(ref r.Stats, $"等级{a.Level} / 生命{a.Vigor} / 集中{a.Attunement} / 持久{a.Endurance} / 体力{a.Vitality?.ToString() ?? "未知"} / 力量{a.Strength} / 敏捷{a.Dexterity} / 智力{a.Intelligence} / 信仰{a.Faith} / 幸运{a.Luck?.ToString() ?? "未知"}");
                        if (r.Health == null) Set(ref r.Health, player.Health);
                    }
                }
            }
        }
        internal static void Depart(Player player, DateTime when)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                Record r;
                if (!Active.TryGetValue(player.SteamId64, out r)) return;
                foreach (var segment in Records.Where(x => x.Source == player && !x.End.HasValue))
                {
                    CapturePing(segment);
                    segment.End = when;
                    segment.Pending = false;
                }
                Active.Remove(player.SteamId64);
                dirty = urgent = true;
            }
        }
        internal static void ApiResult(ulong id, string hours)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                if (finished) return;
                // Playtime belongs to the account, not a specific connection.
                foreach (var r in Records.Where(x => x.Id == id && (!x.End.HasValue || DateTime.Now - x.End.Value < TimeSpan.FromMinutes(1))))
                    Set(ref r.Hours, hours);
            }
        }
        private static void Field(StringBuilder b, string key, string value)
        { if (Valid(value) != null) b.AppendLine(key + "：" + value); }
        internal static bool IsIpLoggingEnabled(string value) => value == "1";

        private static string LocationLabel(string value)
        {
            value = Valid(value);
            if (value == null) return null;
            // Error messages may contain request URLs or IP addresses; never persist them.
            string[] errors = { "WEB ERROR:", "GEOLOCATION FAIL:", "HTTP ERROR", "网络错误：", "地区查询失败：", "HTTP 错误" };
            if (errors.Any(prefix => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return null;
            if (System.Text.RegularExpressions.Regex.IsMatch(value, @"\b(?:[0-9]{1,3}\.){3}[0-9]{1,3}\b")) return null;
            return value;
        }

        internal static string FormatLocations(Dictionary<string, string> addresses, bool includeIp)
        {
            if (addresses.Count == 0) return "";
            var b = new StringBuilder();
            if (includeIp)
            {
                b.AppendLine("出现过的IP及地区：");
                foreach (var address in addresses)
                    b.AppendLine("  " + address.Key + "（" + (LocationLabel(address.Value) ?? "地区未知") + "）");
            }
            else
            {
                var regions = addresses.Values.Select(LocationLabel)
                    .Where(value => value != null && value != "私有地址" && value != "Steam中继")
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                b.AppendLine("出现过的地区：" + (regions.Length == 0 ? "未知" : string.Join("、", regions)));
            }
            return b.ToString();
        }
        private static string FormatPing(ETWPingMonitor.LogPingStats p)
        {
            return string.Format(CultureInfo.InvariantCulture, "平均 {0:0.0} ms / 最低 {1:0.0} ms / 最高 {2:0.0} ms（{3}次采样）", p.Sum / p.Count, p.Min, p.Max, p.Count);
        }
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
                    b.AppendLine("------------------------------------------------------------");
                    Field(b, "Steam ID", Id(account.Key));
                    Field(b, "Steam链接", "https://steamcommunity.com/profiles/" + Id(account.Key));
                    Field(b, "Steam昵称", attempts.LastOrDefault(r => r.Name != null)?.Name);
                    Field(b, "魂3游戏时长", attempts.LastOrDefault(r => r.Hours != null)?.Hours ?? "未知");
                    b.AppendLine("【联机事件】（" + attempts.Count + "条连接或参与记录）");
                    for (int i = 0; i < attempts.Count; i++)
                    {
                        var r = attempts[i];
                        b.AppendLine("第" + (i + 1) + "次");
                        Field(b, "连接尝试", Time(r.TransportStart ?? r.Start));
                        if (r.Continuation) Field(b, "世界参与", "残留连接重新加载角色（未新建P2P连接）");
                        if (r.GapCount > 0) Field(b, "短暂连接波动", r.GapCount + "次");
                        Field(b, "连接成功", Clock(r.Connected));
                        Field(b, "加入世界", Clock(r.Joined));
                        Field(b, "离开连接", r.Interrupted ? "记录结束：" + Clock(r.End) + "，实际断开未知" : r.End.HasValue ? Clock(r.End) : "尚未断开");
                        Field(b, "连接结果", r.Joined.HasValue ? "已加载角色" : r.Connected.HasValue ? "已连接，未取得局内信息" : r.End.HasValue ? "未观察到连接成功" : "连接中");
                        Field(b, "家庭共享", r.Owner.HasValue ? r.Owner.Value == r.Id ? "否" : "是" : "未知");
                        if (r.Owner.HasValue && r.Owner.Value != r.Id)
                        {
                            Field(b, "共享账号主Steam ID", Id(r.Owner.Value));
                            Field(b, "共享账号主Steam链接", "https://steamcommunity.com/profiles/" + Id(r.Owner.Value));
                        }
                        if (r.LeftWorld.HasValue) Field(b, "本地离开世界", Clock(r.LeftWorld));
                        b.AppendLine("【局内信息】：" + (r.Joined.HasValue ? "有" : "无"));
                        Field(b, "玩家编号", r.Slot);
                        Field(b, "角色名称", r.Character);
                        Field(b, "阵营", r.Team);
                        Field(b, "等级与加点", r.Stats);
                        Field(b, "生命值", r.Health);
                        b.AppendLine("【网络信息】");
                        Field(b, "连接方式", string.Join("、", r.Modes));
                        if (r.PingStats.Count > 0) Field(b, "延迟统计", FormatPing(r.PingStats));
                        if (r.Continuation || r.LeftWorld.HasValue) Field(b, "网络统计范围", "同一P2P连接累计观测");
                        b.Append(FormatLocations(r.Source.LogAddresses(), FullAddress));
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
                        string last;
                        if (LastBodies.TryGetValue(path, out last) && last == body && File.Exists(path)) continue;
                        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(temp, prefix + body, new UTF8Encoding(false));
                            if (File.Exists(path)) File.Replace(temp, path, null);
                            else File.Move(temp, path);
                            LastBodies[path] = body;
                        }
                        finally { if (File.Exists(temp)) File.Delete(temp); }
                    }
                    lastSave = now; dirty = urgent = false; return;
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
                if (finished) return;
                finished = true;
                foreach (var r in Records.Where(x => !x.End.HasValue)) { CapturePing(r); r.End = DateTime.Now; r.Interrupted = true; }
                Active.Clear();
                if (Records.Count > 0) Save(DateTime.Now);
            }
        }
    }
}
