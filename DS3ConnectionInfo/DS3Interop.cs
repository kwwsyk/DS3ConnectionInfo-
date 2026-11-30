using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using DS3ConnectionInfo.WinAPI;

namespace DS3ConnectionInfo
{
    /// <summary>
    /// Static class implementing most interactions with the DS3 process.
    /// </summary>
    public static class DS3Interop
    {
        public enum WindowState
        {
            NoWindow,
            Border,
            Borderless
        }

        public enum NetStatus
        {
            None,
            TryCreateSession,
            FailCreateSession,
            Host,
            TryJoinSession,
            FailJoinSession,
            Client,
            OnLeaveSession,
            FailLeaveSession
        }

        /// <summary>
        /// Ways of joining a DS3 online session.
        /// </summary>
        public enum JoinMethod
        {
            None,
            Arena,
            Convenant,
            RedEyeOrb,
            WhiteSign,
            RedSign
        }

        private static readonly JoinMethod[] invTypeToJoinMethod = new JoinMethod[22]
        {
            JoinMethod.None,
            JoinMethod.WhiteSign,
            JoinMethod.RedSign,
            JoinMethod.RedEyeOrb,
            JoinMethod.WhiteSign,
            JoinMethod.None, // 5 Missing from TGA list
            JoinMethod.Convenant,
            JoinMethod.Convenant,
            JoinMethod.None, // (Guardian of Rosaria)
            JoinMethod.Convenant,
            JoinMethod.Convenant,
            JoinMethod.None, // (Avatar)
            JoinMethod.Arena,
            JoinMethod.None, // (Umbasa White)
            JoinMethod.WhiteSign,
            JoinMethod.RedSign,
            JoinMethod.RedSign,
            JoinMethod.RedEyeOrb,
            JoinMethod.RedEyeOrb,
            JoinMethod.None, // (Force Join Session)
            JoinMethod.None, // (Red Hunter)
            JoinMethod.Convenant
        };

        public struct SpEffect
        {
            public int id;
            public float durationLeft;
            public float duration;
            public float interval;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct SpEffectInternal
        {
            [FieldOffset(0x00)]
            public float durationLeft;
            [FieldOffset(0x04)]
            public float duration;
            [FieldOffset(0x08)]
            public float interval;
            [FieldOffset(0x60)]
            public int id;
            [FieldOffset(0x78)]
            public long ptrNext;
            public SpEffect ToSpEffect()
            {
                return new SpEffect { id = id, duration = duration, durationLeft = durationLeft, interval = interval };
            }
        }

        /// <summary>
        /// BaseA (Game) address
        /// </summary>
        public static long BaseA => MainModuleBase + 0x47572B8;

        /// <summary>
        /// BaseB (WorldChrMan) address
        /// </summary>
        public static long BaseB => MainModuleBase + 0x477FDB8;

        /// <summary>
        /// BaseC (GameOptionMan) address
        /// </summary>
        public static long BaseC => MainModuleBase + 0x475AC00;

        /// <summary>
        /// FRPGNet address
        /// </summary>
        public static long BaseE => MainModuleBase + 0x4756E48;

        /// <summary>
        /// SprjSessionManager address
        /// </summary>
        public static long SprjSession => MainModuleBase + 0x4796260;

        /// <summary>
        /// DS3.exe Base Address
        /// </summary>
        // DS3 1.15.2 offsets, verified against the locally working executable.
        private static long mainModuleBase;
        public static long MainModuleBase
        {
            get
            {
                if (!Attached || Process == null)
                    throw new UnauthorizedAccessException("Game process not attached");
                if (mainModuleBase == 0)
                    mainModuleBase = Process.MainModule.BaseAddress.ToInt64();
                return mainModuleBase;
            }
        }

        internal static bool HasGameExited()
        {
            var process = Process;
            if (process == null || !Attached) return true;
            try { return process.HasExited; }
            catch (InvalidOperationException) { return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        internal static bool IsMemoryUnavailable(Exception error)
        {
            if (error is UnauthorizedAccessException)
                return error.Message == "ReadProcessMemory Failed" ||
                    error.Message == "WriteProcessMemory Failed" ||
                    error.Message == "Game process not attached" ||
                    error.Message == "Null pointer in memory chain";
            var win32 = error as System.ComponentModel.Win32Exception;
            return win32 != null && (win32.NativeErrorCode == 299 || win32.NativeErrorCode == 6 ||
                win32.NativeErrorCode == 5 || win32.NativeErrorCode == 87 || win32.NativeErrorCode == 998);
        }

        /// <summary>
        /// Apply Effect script x86_64
        /// </summary>
        private static byte[] applyEffect = "48A10000000000000000488BD048A1788E764401000000488B80800000004C8BC0488BC84883EC4849BE406C88400100000041FFD64883C448C3".HexToBytes();

        /// <summary>
        /// Session Disconnect script x86_64
        /// </summary>
        private static byte[] leaveSession = "48B89009784401000000488B084883EC2849BEF0B7DE400100000041FFD64883C428C3".HexToBytes();

        private static IntPtr ds3WindowedLong = new IntPtr(0x14ca0000);
        private static RECT prevWindowRect;

        public static bool Borderless { get; private set; }

        /// <summary>
        /// If true, is attached to the Dark Souls III process.
        /// </summary>
        public static bool Attached => ProcHandle != IntPtr.Zero;

        public static Process Process { get; private set; }

        public static IntPtr ProcHandle { get; private set; }

        public static IntPtr WinHandle { get; private set; }

        public static uint WinThread { get; private set; }

        public static bool FindWindow()
        {
            WinHandle = IntPtr.Zero;
            do
            {
                WinHandle = User32.FindWindowEx(IntPtr.Zero, WinHandle, null, "DARK SOULS III");
                WinThread = User32.GetWindowThreadProcessId(WinHandle, out uint pid);
                if (pid == Process.Id) { return true; }
            } while (WinHandle != IntPtr.Zero);

            WinThread = 0;
            return false;
        }

        public static void MakeBorderless(bool b)
        {
            if (Attached && b && !Borderless)
            {
                User32.GetWindowRect(WinHandle, out prevWindowRect);

                int w = User32.GetSystemMetrics(0);
                int h = User32.GetSystemMetrics(1);

                User32.SetWindowLongPtr(WinHandle, -16, new IntPtr(0x90000000L)); // POPUP | VISIBLE
                User32.SetWindowPos(WinHandle, IntPtr.Zero, 0, 0, w, h, 0x20); // SWP_FRAMECHANGED

                Borderless = true;
            }
            if (Attached && !b && Borderless)
            {
                User32.SetWindowLongPtr(WinHandle, -16, ds3WindowedLong);
                User32.SetWindowPos(WinHandle, IntPtr.Zero, prevWindowRect.x1, prevWindowRect.y1,
                    prevWindowRect.x2 - prevWindowRect.x1, prevWindowRect.y2 - prevWindowRect.y1, 0x20);

                Borderless = false;
            }
        }

        public static bool TryAttach()
        {
            if (Attached && !HasGameExited()) return true;
            if (Attached || Process != null) Detach();

            Process[] pArr = Process.GetProcessesByName("DarkSoulsIII");
            if (pArr.Length == 0) return false;

            Process = pArr[0];
            for (int i = 1; i < pArr.Length; i++) pArr[i].Dispose();
            try
            {
                ProcHandle = Kernel32.OpenProcess(ProcessAccessFlags.AllAccess, false, Process.Id);
                if (ProcHandle == IntPtr.Zero || HasGameExited()) { Detach(); return false; }
                return true;
            }
            catch (InvalidOperationException) { Detach(); return false; }
            catch (System.ComponentModel.Win32Exception) { Detach(); return false; }
        }

        /// <summary>
        /// Close the link between the memory manager and the process.
        /// </summary>
        public static void Detach()
        {
            if (Process != null)
            {
                Process.Dispose();
                Process = null;
            }

            if (ProcHandle != IntPtr.Zero) Kernel32.CloseHandle(ProcHandle);
            ProcHandle = IntPtr.Zero;
            mainModuleBase = 0;
            Borderless = false;
            WinHandle = IntPtr.Zero;
            WinThread = 0;
        }

        public static bool IsGameFocused()
        {
            return User32.GetForegroundWindow() == WinHandle;
        }

        public static long GetPlayerBase(int slot)
        {
            return MemoryManager.ReadGenericPtr<long>(ProcHandle, BaseB, 0x40, 0x38 * slot);
        }

        public static PlayerAttributes GetPlayerAttributes(long character)
        {
            return PlayerAttributes.Read(character,
                (address, length) => MemoryManager.ReadByteArray(ProcHandle, address, length));
        }

        public static Steamworks.CSteamID GetPlayerSteamId(int slot)
        {
            string sid = MemoryManager.ReadStringPtr(ProcHandle, 32, Encoding.Unicode, BaseB, 0x40, 0x38 * slot, 0x1FA0, 0x7D8);
            if (ulong.TryParse(sid, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id)) return new Steamworks.CSteamID(id);
            return new Steamworks.CSteamID(0);
        }

        public static string GetPlayerName(int slot)
        {
            return MemoryManager.ReadStringPtrNT(ProcHandle, 32, Encoding.Unicode, BaseB, 0x40, 0x38 * slot, 0x1FA0, 0x88);
        }

        public static int GetPlayerTeam(int slot)
        {
            return MemoryManager.ReadGenericPtr<int>(ProcHandle, BaseB, 0x40, 0x38 * slot, 0x74);
        }

        public static long GetPlayerNetHandle(int slot)
        {
            return MemoryManager.ReadGenericPtr<long>(ProcHandle, BaseB, 0x40, 0x38 * slot, 0x1FD0, 0x8);
        }

        /// <summary>
        /// Bypasses SessionInfo Steam ID spoofing.
        /// Adaptation of a Lua CE script by Amir.
        /// </summary>
        /// <param name="slot"></param>
        /// <returns></returns>
        public static Steamworks.CSteamID GetTruePlayerSteamId(int slot)
        {
            long sprjSessionPtr = MemoryManager.ReadGenericPtr<long>(ProcHandle, SprjSession);
            long playerNetHandle = GetPlayerNetHandle(slot);
            if (sprjSessionPtr != 0 && playerNetHandle != 0)
            {
                long conn = MemoryManager.ReadGenericPtr<long>(ProcHandle, sprjSessionPtr + 0x18) + 0x68;
                if (conn != 0)
                {
                    for (int i = 0; i <= 100; i++)
                    {
                        long ptr = MemoryManager.ReadGenericPtr<long>(ProcHandle, conn);
                        long ptr2 = MemoryManager.ReadGenericPtr<long>(ProcHandle, conn + 8);
                        if (0 == ptr || ptr + 8 * i >= ptr2) continue;

                        long currHandle = MemoryManager.ReadGenericPtr<long>(ProcHandle, ptr + 8 * i, 13 * 8);
                        ulong currSteamId = MemoryManager.ReadGenericPtr<ulong>(ProcHandle, ptr + 8 * i, 25 * 8);
                        if (playerNetHandle == currHandle)
                            return new Steamworks.CSteamID(currSteamId);
                    }
                }
            }

            return new Steamworks.CSteamID(0);
        }

        public static void ApplyEffect(int effectId)
        {
            // Patch a private copy with relocated addresses, as in the working 1.15.2 build.
            byte[] script = (byte[])applyEffect.Clone();
            Array.Copy(BitConverter.GetBytes(BaseB), 0, script, 0x0F, 8);
            Array.Copy(BitConverter.GetBytes(MainModuleBase + 0x88F710), 0, script, 0x2A, 8);
            MemoryManager.ExecuteFunction(ProcHandle, script, new Dictionary<int, object>()
            {
                { 0x2, effectId }
            });
        }

        public static void LeaveSession()
        {
            byte[] script = (byte[])leaveSession.Clone();
            Array.Copy(BitConverter.GetBytes(SprjSession), 0, script, 0x02, 8);
            Array.Copy(BitConverter.GetBytes(MainModuleBase + 0xDF7A00), 0, script, 0x13, 8);
            MemoryManager.ExecuteFunction(ProcHandle, script);
        }

        public static NetStatus GetNetworkState()
        {
            // Do not dereference address zero if the session manager is not constructed yet.
            long manager = MemoryManager.ReadGeneric<long>(ProcHandle, SprjSession);
            if (manager == 0) throw new UnauthorizedAccessException("Null pointer in memory chain");
            return MemoryManager.ReadGeneric<NetStatus>(ProcHandle, manager + 0x16C);
        }

        internal static bool TryGetNetworkState(out NetStatus status)
        {
            status = NetStatus.None;
            if (HasGameExited()) return false;
            try
            {
                var value = GetNetworkState();
                if (!Enum.IsDefined(typeof(NetStatus), value)) return false;
                if (HasGameExited()) return false;
                status = value;
                return true;
            }
            catch (Exception error) when (IsMemoryUnavailable(error)) { return false; }
        }

        public static bool InLoadingScreen()
        {
            try
            {   // Current animation undefined
                return MemoryManager.ReadGenericPtr<int>(ProcHandle, BaseB, 0x80, 0x1F90, 0x80, 0xC8) == -1;
            }
            catch (Exception)
            {
                return true;
            }
        }

        public static bool IsMyWorld()
        {
            return MemoryManager.ReadGenericPtr<int>(ProcHandle, BaseC, 0xB1E) == 1;
        }

        public static IEnumerable<SpEffect> ActiveSpEffects()
        {
            long addrNext = MemoryManager.ReadGenericPtr<long>(ProcHandle, BaseA, 0x10, 0x920, 0x8);

            while (addrNext != 0)
            {
                SpEffectInternal fx = MemoryManager.ReadGeneric<SpEffectInternal>(ProcHandle, addrNext);
                addrNext = fx.ptrNext;
                yield return fx.ToSpEffect();
            }
        }

        public static bool IsSearchingInvasion()
        {
            foreach (SpEffect fx in ActiveSpEffects())
            {
                if (fx.id == 9200) return true;
            }
            return false;
        }

        public static JoinMethod GetJoinMethod()
        {
            int invType = MemoryManager.ReadGenericPtr<int>(ProcHandle, BaseC, 0xC54);
            if (invType > 0 || invType < -21) return JoinMethod.None;
            else return invTypeToJoinMethod[-invType];
        }
    }
}
