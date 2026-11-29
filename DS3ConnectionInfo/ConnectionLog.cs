using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace DS3ConnectionInfo
{
    // Local diagnostic log. Never sends log data anywhere.
    internal static class ConnectionLog
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<ulong, string> Last = new Dictionary<ulong, string>();
        private static readonly Dictionary<ulong, DateTime> LastSample = new Dictionary<ulong, DateTime>();
        private static readonly Dictionary<ulong, string> LastEndpoint = new Dictionary<ulong, string>();
        private static readonly Dictionary<ulong, string> LastApi = new Dictionary<ulong, string>();
        private static readonly bool Enabled = Environment.GetEnvironmentVariable("DS3_CONNECTION_LOG") != "0";
        private static readonly bool FullAddress = Environment.GetEnvironmentVariable("DS3_LOG_FULL_IP") == "1";
        private static readonly string Fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DS3ConnectionInfo");
        private static readonly string Preferred = GetPreferredRoot();
        private static bool useFallback;
        private static DateTime retryAfter;
        private static DateTime logDay;

        private static string GetPreferredRoot()
        {
            const string prefix = "--log-root=";
            string arg = Environment.GetCommandLineArgs().Skip(1).LastOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal));
            if (arg != null && Path.IsPathRooted(arg.Substring(prefix.Length))) return arg.Substring(prefix.Length);
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private static void NewDay(DateTime now)
        {
            if (logDay == now.Date) return;
            logDay = now.Date;
            Last.Clear();
            LastSample.Clear();
            LastEndpoint.Clear();
            LastApi.Clear();
        }

        private static void Append(string kind, object data, DateTime now)
        {
            if (!Enabled || now < retryAfter) return;
            string line = JsonConvert.SerializeObject(new { time = now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture), kind, data }) + Environment.NewLine;
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    string root = useFallback ? Fallback : Preferred;
                    string dir = Path.Combine(root, "connection_log", now.ToString("yy.MM", CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, now.ToString("MM.dd", CultureInfo.InvariantCulture) + ".txt"), line, new UTF8Encoding(false));
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException || ex is NotSupportedException)
                {
                    if (!useFallback) { useFallback = true; continue; }
                    retryAfter = now.AddMinutes(1);
                    Trace.TraceWarning("Connection log unavailable; will retry.");
                    return;
                }
            }
        }

        internal static void Observe(Player player)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                NewDay(now);
                ulong id = player.SteamId64;
                string idText = id.ToString(CultureInfo.InvariantCulture);
                var info = new
                {
                    steamId64 = idText,
                    steamProfile = "https://steamcommunity.com/profiles/" + idText,
                    steamName = player.SteamName,
                    characterSlot = player.CharSlot,
                    characterName = player.CharName,
                    teamId = player.TeamId,
                    team = player.TeamName,
                    region = player.Region,
                    level = player.Level,
                    vigor = player.Vigor,
                    attunement = player.Attunement,
                    endurance = player.Endurance,
                    strength = player.Strength,
                    dexterity = player.Dexterity,
                    intelligence = player.Intelligence,
                    faith = player.Faith,
                    sharing = player.SharedGame,
                    ds3Hours = player.DS3Hours,
                    connection = player.LogConnectionState
                };
                string signature = JsonConvert.SerializeObject(info);
                string old;
                DateTime sampled;
                bool first = !Last.TryGetValue(id, out old);
                bool changed = first || old != signature;
                if (changed || !LastSample.TryGetValue(id, out sampled) || now - sampled >= TimeSpan.FromSeconds(30))
                {
                    Append(first ? "player_observed" : changed ? "player_update" : "player_sample", new
                    {
                        player = info,
                        health = player.Health,
                        ping = player.Ping,
                        averagePing = player.AveragePing,
                        jitter = player.Jitter,
                        latePacketRatio = player.LatePacketRatio
                    }, now);
                    Last[id] = signature;
                    LastSample[id] = now;
                }
                Endpoint(player, now);
            }
        }

        private static void Endpoint(Player player, DateTime now)
        {
            string address = player.LogRemoteAddress;
            if (string.IsNullOrEmpty(address)) return;
            // Mask host octet by default. Do not persist the raw address unless explicitly enabled.
            string stored = address;
            if (!FullAddress)
            {
                int lastDot = address.LastIndexOf('.');
                stored = lastDot >= 0 ? address.Substring(0, lastDot + 1) + "x" : "[masked]";
            }
            string endpoint = address + "|" + player.LogConnectionState + "|" + player.LogUsingRelay;
            string old;
            if (LastEndpoint.TryGetValue(player.SteamId64, out old) && old == endpoint) return;
            LastEndpoint[player.SteamId64] = endpoint;
            Append("endpoint_observed", new
            {
                steamId64 = player.SteamId64.ToString(CultureInfo.InvariantCulture),
                address = stored,
                relay = player.LogUsingRelay,
                connection = player.LogConnectionState
            }, now);
        }

        internal static void Depart(ulong id)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                NewDay(now);
                Append("player_departed", new { steamId64 = id.ToString(CultureInfo.InvariantCulture) }, now);
                Last.Remove(id);
                LastSample.Remove(id);
                LastEndpoint.Remove(id);
            }
        }

        internal static void ApiResult(ulong id, string sharing, string hours)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                var now = DateTime.Now;
                NewDay(now);
                string signature = sharing + "|" + hours;
                string old;
                if (LastApi.TryGetValue(id, out old) && old == signature) return;
                LastApi[id] = signature;
                Append("steam_api_result", new { steamId64 = id.ToString(CultureInfo.InvariantCulture), sharing, ds3Hours = hours }, now);
            }
        }
    }
}
