using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Media;
using Steamworks;
using System.Text.RegularExpressions;

namespace DS3ConnectionInfo
{
    public class Player
    {



        private static Dictionary<CSteamID, Player> activePlayers = new Dictionary<CSteamID, Player>();

        private P2PSessionState_t sessionState;
        private DateTime? missingSince;
        internal bool LogMissing => missingSince.HasValue;
        private readonly object networkGate = new object();
        private string currentAddressKey;
        private readonly Dictionary<string, string> observedAddresses = new Dictionary<string, string>();
        private ETWPingMonitor.LogPingStats completedPing;
        internal Dictionary<string, string> LogAddresses()
        {
            lock (networkGate) return new Dictionary<string, string>(observedAddresses);
        }
        internal ETWPingMonitor.LogPingStats LogPingStats()
        {
            var result = completedPing;
            if (NetId != 0) result.Merge(ETWPingMonitor.GetLogStats(NetId));
            return result;
        }
        private static bool IsPrivateAddress(byte[] ip) =>
            ip[0] == 10 || ip[0] == 127 || (ip[0] == 192 && ip[1] == 168) ||
            (ip[0] == 172 && ip[1] >= 16 && ip[1] <= 31) ||
            (ip[0] == 169 && ip[1] == 254);
        private ulong? licenseOwner;
        // Callbacks and player polling run on the WPF dispatcher thread.
        private static readonly Dictionary<CSteamID, KeyValuePair<DateTime, ulong>> pendingOwners =
            new Dictionary<CSteamID, KeyValuePair<DateTime, ulong>>();
        private static readonly TimeSpan PendingOwnerLifetime = TimeSpan.FromSeconds(15);

        internal static void OnAuthTicketResponse(ValidateAuthTicketResponse_t response)
        {
            if (response.m_eAuthSessionResponse != EAuthSessionResponse.k_EAuthSessionResponseOK)
            {
                // Cancellation/failure is not evidence of a different owner.
                pendingOwners.Remove(response.m_SteamID);
                return;
            }
            ulong owner = response.m_OwnerSteamID.m_SteamID;
            if (owner == 0 || response.m_SteamID.m_SteamID == 0) return;
            Player player;
            if (activePlayers.TryGetValue(response.m_SteamID, out player))
                player.licenseOwner = owner;
            else
                pendingOwners[response.m_SteamID] = new KeyValuePair<DateTime, ulong>(DateTime.UtcNow, owner);
        }

        internal static void ResetAuthInfo()
        {
            pendingOwners.Clear();
            foreach (Player player in activePlayers.Values) player.licenseOwner = null;
        }

        public CSteamID SteamID { get; private set; }
        public string SteamName { get; private set; }
        public ulong NetId { get; private set; }
        private string region;
        public string Region { get => region == "[STEAM RELAY]" ? UiText.Current["SteamRelay"] : region; private set => region = value; }
        public string CharSlot { get; private set; }
        public string CharName { get; private set; }
        public int TeamId { get; private set; }

        public PlayerAttributes Attributes { get; private set; }
        public int? Level => Attributes?.Level;
        public int? Vigor => Attributes?.Vigor;
        public int? Attunement => Attributes?.Attunement;
        public int? Endurance => Attributes?.Endurance;
        public int? Vitality => Attributes?.Vitality;
        public int? Luck => Attributes?.Luck;
        public int? Strength => Attributes?.Strength;
        public int? Dexterity => Attributes?.Dexterity;
        public int? Intelligence => Attributes?.Intelligence;
        public int? Faith => Attributes?.Faith;
        public string Health => Attributes?.Health ?? "—";

        public string TeamName => Team.GetTeamFromId(TeamId).Name;
        public TeamAllegiance TeamAlliegance => Team.GetTeamFromId(TeamId).Allegiance;
        public ulong SteamId64 => SteamID.m_SteamID;
        public double Ping => ETWPingMonitor.GetPing(NetId);
        public double AveragePing => ETWPingMonitor.GetAveragePing(NetId);
        public double Jitter => ETWPingMonitor.GetJitter(NetId);
        public double LatePacketRatio => ETWPingMonitor.GetLatePacketRatio(NetId);

        public SolidColorBrush SteamNameColor => new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            (CharSlot == "") ? Settings.Default.ConnectingColor : "#FFFFFFFF"));
        public SolidColorBrush TeamColor => new SolidColorBrush((Color)ColorConverter.ConvertFromString(Team.GetTeamFromId(TeamId).Color));

        internal string LogConnectionState => sessionState.m_bConnectionActive != 0 ? "active" : sessionState.m_bConnecting != 0 ? "connecting" : "inactive";
        internal bool LogUsingRelay => sessionState.m_bUsingRelay != 0;
        internal string LogRemoteAddress => sessionState.m_nRemoteIP == 0 ? null :
            new IPAddress(BitConverter.GetBytes(sessionState.m_nRemoteIP).Reverse().ToArray()).ToString();

        public string SharedGame => !licenseOwner.HasValue ? "?" :
            licenseOwner.Value == SteamId64 ? UiText.Current["SharingNo"] : UiText.Current["SharingYes"];
        public ulong? LicenseOwnerSteamId => licenseOwner;
        public string DS3Hours => OptionalSteamInfo.Get(SteamId64);

        public string OverlayName => GetOverlayName();
        private string GetOverlayName()
        {
            string[] keyNames = new string[2] { "SteamName", "CharName" };
            string fmt = (CharSlot == "") ? Settings.Default.NameFormatConnecting : Settings.Default.NameFormat;
            return FormatUtils.NamedFormat(fmt, keyNames, SteamName, CharName);
        }

        public string PingColor
        {
            get
            {
                switch (Ping)
                {
                    case -1:
                        return Settings.Default.TextColor;
                    case double n when (n <= 50):
                        return Settings.Default.PingColor1;
                    case double n when (n <= 100):
                        return Settings.Default.PingColor2;
                    case double n when (n <= 200):
                        return Settings.Default.PingColor3;
                    default:
                        return Settings.Default.PingColor4;
                }
            }
        }

        private Player(CSteamID steamID)
        {
            SteamID = steamID;
            SteamName = SteamFriends.GetFriendPersonaName(steamID);
            KeyValuePair<DateTime, ulong> pending;
            if (pendingOwners.TryGetValue(steamID, out pending))
            {
                if (DateTime.UtcNow - pending.Key <= PendingOwnerLifetime)
                    licenseOwner = pending.Value;
                pendingOwners.Remove(steamID);
            }

            NetId = 0;
            sessionState = new P2PSessionState_t();

            CharSlot = "";
            TeamId = -1;
            CharName = "";
        }

        private void UpdateNetInfo(P2PSessionState_t session)
        {
            bool endpointChanged = sessionState.m_nRemoteIP != session.m_nRemoteIP ||
                sessionState.m_nRemotePort != session.m_nRemotePort;
            bool modeChanged = sessionState.m_bUsingRelay != session.m_bUsingRelay;
            sessionState = session;
            if (endpointChanged)
            {
                if (NetId != 0)
                {
                    completedPing.Merge(ETWPingMonitor.GetLogStats(NetId));
                    ETWPingMonitor.Unregister(NetId);
                }
                byte[] ipBytes = BitConverter.GetBytes(session.m_nRemoteIP).Reverse().ToArray();
                NetId = session.m_nRemoteIP == 0 ? 0 :
                    (ulong)session.m_nRemotePort << 32 | BitConverter.ToUInt32(ipBytes, 0);
                if (NetId != 0) ETWPingMonitor.Register(NetId);
            }
            if (!endpointChanged && !modeChanged) return;
            if (session.m_nRemoteIP == 0) { lock (networkGate) { currentAddressKey = null; Region = null; } return; }
            string address = LogRemoteAddress;
            bool relay = LogUsingRelay;
            string label = relay ? "Steam中继" : IsPrivateAddress(IPAddress.Parse(address).GetAddressBytes()) ? "私有地址" : null;
            string key = address + (relay ? " [relay]" : "");
            bool query = false;
            lock (networkGate)
            {
                currentAddressKey = key;
                if (!observedAddresses.ContainsKey(key))
                {
                    observedAddresses.Add(key, label);
                    query = label == null;
                }
                string known = observedAddresses[key];
                Region = relay ? "[STEAM RELAY]" : known ?? "...";
            }
            ConnectionLog.NetworkChanged();
            if (query)
                IpLocationAPI.GetLocationAsync(address, result =>
                {
                    lock (networkGate)
                    {
                        observedAddresses[key] = result;
                        if (currentAddressKey == key) Region = result;
                    }
                    ConnectionLog.NetworkChanged();
                });
        }

        public static IEnumerable<Player> ActivePlayers()
        {
            return activePlayers.Values.AsEnumerable();
        }

        public static void UpdateInGameInfo()
        {
            // Invalidate first: disconnected/unloaded/reused slots must never retain old values.
            foreach (Player player in activePlayers.Values)
            {
                player.CharSlot = "";
                player.CharName = "";
                player.TeamId = -1;
                player.Attributes = null;
            }
            for (int slot = 1; slot <= 5; slot++)
            {
                try
                {
                    long character = DS3Interop.GetPlayerBase(slot);
                    if (character == 0) continue;
                    CSteamID id = DS3Interop.GetTruePlayerSteamId(slot);
                    if (!activePlayers.TryGetValue(id, out Player player)) continue;
                    string name = DS3Interop.GetPlayerName(slot);
                    int team = DS3Interop.GetPlayerTeam(slot);
                    PlayerAttributes attributes = null;
                    try { attributes = DS3Interop.GetPlayerAttributes(character); }
                    catch (UnauthorizedAccessException) { }
                    // Reject reads spanning a leave/join transition, even if the slot was reused.
                    if (DS3Interop.GetPlayerBase(slot) != character ||
                        DS3Interop.GetTruePlayerSteamId(slot) != id) continue;
                    player.CharSlot = slot.ToString();
                    player.CharName = name;
                    player.TeamId = team;
                    player.Attributes = attributes;
                }
                catch (Exception) { } // Network and character lifetimes are independent.
            }
        }

        public static void UpdatePlayerList()
        {
            // There's probably a better way to get all current active P2P connections,
            // but I couldn't find one. The SessionInfo pointers are not reliable as 
            // players can spoof their Steam ID there.
            var now = DateTime.UtcNow;
            foreach (var id in pendingOwners.Where(pair => now - pair.Value.Key > PendingOwnerLifetime).Select(pair => pair.Key).ToList())
                pendingOwners.Remove(id);
            var seen = new HashSet<CSteamID>();
            var failed = new HashSet<CSteamID>();
            int cnt = SteamFriends.GetCoplayFriendCount();
            // Continue polling existing peers even when the coplay list changes.
            var candidates = new HashSet<CSteamID>(activePlayers.Keys);
            for (int i = 0; i < cnt; i++) candidates.Add(SteamFriends.GetCoplayFriend(i));
            foreach (CSteamID id in candidates)
            {
                P2PSessionState_t session;
                if (!SteamNetworking.GetP2PSessionState(id, out session)) continue;
                if (session.m_bConnectionActive == 0 && session.m_bConnecting == 0)
                {
                    if (session.m_eP2PSessionError != 0) failed.Add(id);
                    continue;
                }
                seen.Add(id);
                Player player;
                if (!activePlayers.TryGetValue(id, out player))
                    activePlayers[id] = player = new Player(id);
                player.missingSince = null;
                player.UpdateNetInfo(session);
                OptionalSteamInfo.Request(id.m_SteamID);
            }
            foreach (var pair in activePlayers.ToList())
            {
                if (seen.Contains(pair.Key)) continue;
                var player = pair.Value;
                if (!player.missingSince.HasValue) player.missingSince = now;
                if (!failed.Contains(pair.Key) && now - player.missingSince.Value < TimeSpan.FromSeconds(1)) continue;
                ConnectionLog.Depart(player, player.missingSince.Value.ToLocalTime());
                ETWPingMonitor.Unregister(player.NetId);
                activePlayers.Remove(pair.Key);
                pendingOwners.Remove(pair.Key);
            }
        }
    }

    // Optional web queries. No credentials are embedded in the application.
    internal static class OptionalSteamInfo
    {
        private sealed class Entry
        {
            public string Hours = "…";
            public DateTime RetryAfter;
            public bool Busy;
        }
        private static readonly object Gate = new object();
        private static readonly Dictionary<ulong, Entry> Cache = new Dictionary<ulong, Entry>();
        private static readonly System.Net.Http.HttpClient Http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        private static readonly System.Threading.SemaphoreSlim Slots = new System.Threading.SemaphoreSlim(2);
        private static string Key => Environment.GetEnvironmentVariable("DS3_STEAM_API_KEY");
        internal static string Get(ulong id)
        {
            if (string.IsNullOrWhiteSpace(Key)) return "—";
            lock (Gate)
            {
                Entry e;
                if (!Cache.TryGetValue(id, out e)) return "…";
                return e.Hours;
            }
        }
        internal static void Request(ulong id)
        {
            string key = Key;
            if (string.IsNullOrWhiteSpace(key) || id == 0) return;
            Entry e;
            lock (Gate)
            {
                if (!Cache.TryGetValue(id, out e))
                {
                    if (Cache.Count >= 2048) return;
                    Cache[id] = e = new Entry();
                }
                if (e.Busy || DateTime.UtcNow < e.RetryAfter) return;
                e.Busy = true;
            }
            _ = Task.Run(async () =>
            {
                string hours = null;
                await Slots.WaitAsync().ConfigureAwait(false);
                try
                {
                    string args = "?key=" + Uri.EscapeDataString(key.Trim()) + "&steamid=" + id.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        var json = Newtonsoft.Json.Linq.JObject.Parse(await Http.GetStringAsync("https://api.steampowered.com/IPlayerService/GetOwnedGames/v0001/" + args + "&include_played_free_games=1&appids_filter%5B0%5D=374320&format=json").ConfigureAwait(false));
                        var games = json.SelectToken("response.games") as Newtonsoft.Json.Linq.JArray;
                        if (games != null) foreach (var game in games)
                        {
                            int minutes;
                            if ((int?)game["appid"] == 374320 && int.TryParse((string)game["playtime_forever"], out minutes) && minutes >= 0)
                                hours = (minutes / 60.0).ToString("0.0", CultureInfo.InvariantCulture) + " h";
                        }
                    }
                    catch (Exception) { }
                }
                finally
                {
                    Slots.Release();
                    lock (Gate)
                    {
                        e.Hours = hours ?? (e.Hours == "…" ? "?" : e.Hours);
                        e.RetryAfter = DateTime.UtcNow.AddMinutes(hours != null ? 30 : 5);
                        e.Busy = false;
                        hours = e.Hours;
                    }
                    ConnectionLog.ApiResult(id, hours);
                }
            });
        }
    }
}
