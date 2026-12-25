using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace PcLink
{
    // Default LAN connection only. WinINET owns its backing registry format.
    internal sealed class SystemProxy
    {
        private const int Direct = 1, Manual = 2, Script = 4, AutoDetect = 8;
        private readonly string journal;
        private static readonly object Gate = new object();

        internal SystemProxy(string dataDir)
        {
            if (String.IsNullOrWhiteSpace(dataDir)) throw new ArgumentException("缺少应用数据目录。");
            journal = Path.Combine(Path.GetFullPath(dataDir), "wininet-state.dpapi");
        }

        private sealed class Settings
        {
            internal int Flags;
            internal string Server, Bypass, Pac;

            internal bool Same(Settings other)
            {
                return Flags == other.Flags && Server == other.Server &&
                       Bypass == other.Bypass && Pac == other.Pac;
            }

            internal Settings Local(int port,bool bypassLan,bool global)
            {
                string addr = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                return new Settings {
                    Flags = Direct | Manual, Server = "http=" + addr + ";https=" + addr,
                    // Global applies only the explicit LAN choice, not a previous proxy's exceptions.
                    Bypass = global ? (bypassLan ? BuildBypass("") : "") :
                             (bypassLan ? BuildBypass(Bypass) : Bypass), Pac = Pac
                };
            }
        }

        private static string BuildBypass(string previous)
        {
            // Respect configured exclusions. Large lists can fail either a WinINET
            // option query or a rewrite even when they are accepted by Settings.
            if (!String.IsNullOrEmpty(previous)) return previous;
            var result = new StringBuilder(previous);
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in previous.Split(';')) known.Add(entry.Trim());
            var local = new List<string> {
                "localhost", "*.localhost", "127.*", "[::1]", "*.local", "<local>",
                "10.*", "192.168.*", "169.254.*", "[fc*:*]", "[fd*:*]",
                "[fe8*:*]", "[fe9*:*]", "[fea*:*]", "[feb*:*]"
            };
            for (int i = 16; i <= 31; i++)
                local.Add("172." + i.ToString(CultureInfo.InvariantCulture) + ".*");
            foreach (string entry in local)
            {
                if (!known.Add(entry)) continue;
                if (result.Length != 0 && result[result.Length - 1] != ';') result.Append(';');
                result.Append(entry);
            }
            return result.ToString();
        }

        private sealed class Lease
        {
            internal Settings Before, Applied;

            // A failed WinINET call can leave only part of the option list written.
            // Never use this weaker comparison on disconnect or crash recovery.
            internal bool IsPartialWrite(Settings now)
            {
                return now.Pac == Before.Pac &&
                       (now.Flags == Applied.Flags || now.Flags == Before.Flags) &&
                       (now.Server == Applied.Server || now.Server == Before.Server) &&
                       (now.Bypass == Applied.Bypass || now.Bypass == Before.Bypass);
            }
        }

        internal bool HasExistingProxy()
        {
            lock (Gate)
            {
                Settings now = WinInet.Read();
                Lease lease = Load();
                return (now.Flags & (Manual | Script)) != 0 &&
                       (lease == null || !now.Same(lease.Applied));
            }
        }

        internal bool IsOurs()
        {
            lock (Gate)
            {
                Lease lease = Load();
                return lease != null && WinInet.Read().Same(lease.Applied);
            }
        }

        internal void Enable(int port,bool bypassLan=true,bool global=false)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException("port");
            lock (Gate)
            {
                WinInet.EnsurePerUser();
                Lease previous = Load();
                Settings current = WinInet.Read();
                if (previous != null)
                {
                    if (current.Same(previous.Applied))
                    {
                        if (current.Same(previous.Before.Local(port,bypassLan,global))) return;
                        throw new InvalidOperationException("请先断开当前连接，再更换本地代理端口。");
                    }
                    // A previous process exited before applying, or an external change won.
                    File.Delete(journal);
                    if (!current.Same(previous.Before))
                        throw new InvalidOperationException("系统代理已被其他程序更改。已保留现有设置，请重新连接。");
                }
                if ((current.Flags & Script) != 0)
                    throw new InvalidOperationException("系统正在使用自动配置脚本（PAC），无法自动接管代理。");
                if ((current.Flags & Manual) != 0)
                    throw new InvalidOperationException("系统代理已被其他程序启用，请先关闭其他代理。");
                if ((current.Flags & ~(Direct | Manual | AutoDetect)) != 0 ||
                    ((current.Flags & Manual) != 0 && String.IsNullOrWhiteSpace(current.Server)))
                    throw new InvalidOperationException("当前系统代理配置无法完整还原，未更改系统设置。");
                var lease = new Lease { Before = current, Applied = current.Local(port,bypassLan,global) };
                if (current.Same(lease.Applied))
                    throw new InvalidOperationException("该端口已被原系统代理使用，请更换本地端口。");

                // An unreadable or unwritable recovery record must never result in a takeover.
                Save(lease);
                if (!WinInet.Read().Same(current))
                {
                    File.Delete(journal);
                    throw new InvalidOperationException("系统代理设置在连接过程中发生变化，请重新连接。");
                }
                bool committed = false;
                try
                {
                    WinInet.Write(lease.Applied);
                    committed = true;
                    if (!WinInet.Read().Same(lease.Applied))
                        throw new InvalidOperationException("Windows 没有按预期应用代理设置。");
                }
                catch
                {
                    RestoreLease(Load(), !committed);
                    throw;
                }
            }
        }

        internal void Restore()
        {
            lock (Gate) RestoreLease(Load(), false);
        }

        private void RestoreLease(Lease lease, bool failedWrite)
        {
            if (lease == null) return;
            Settings now = WinInet.Read();
            if (now.Same(lease.Applied) ||
                (failedWrite && !now.Same(lease.Before) && lease.IsPartialWrite(now)))
            {
                WinInet.EnsurePerUser();
                if (!WinInet.Read().Same(now)) return;
                WinInet.Write(lease.Before);
                if (!WinInet.Read().Same(lease.Before))
                    throw new InvalidOperationException("系统未能完整还原代理设置，已保留恢复记录。");
            }
            // Changes made by the user or another proxy always take priority.
            File.Delete(journal);
        }

        private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("PcLink.WinInet.LAN.v1");

        private static void Serialize(BinaryWriter writer, Settings value)
        {
            writer.Write(value.Flags);
            writer.Write(value.Server);
            writer.Write(value.Bypass);
            writer.Write(value.Pac);
        }

        private static Settings Deserialize(BinaryReader reader)
        {
            return new Settings { Flags = reader.ReadInt32(), Server = reader.ReadString(),
                                  Bypass = reader.ReadString(), Pac = reader.ReadString() };
        }

        private void Save(Lease lease)
        {
            byte[] encrypted;
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes, new UTF8Encoding(false, true)))
            {
                Serialize(writer, lease.Before);
                Serialize(writer, lease.Applied);
                writer.Flush();
                byte[] plain = bytes.ToArray();
                try { encrypted = ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser); }
                finally { Array.Clear(plain, 0, plain.Length); }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(journal));
            string temp = journal + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(encrypted, 0, encrypted.Length);
                    file.Flush(true);
                }
                File.Move(temp, journal);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private Lease Load()
        {
            byte[] encrypted;
            try { encrypted = File.ReadAllBytes(journal); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            try
            {
                byte[] plain = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
                try
                {
                    using (var stream = new MemoryStream(plain, false))
                    using (var reader = new BinaryReader(stream, new UTF8Encoding(false, true)))
                    {
                        var lease = new Lease { Before = Deserialize(reader), Applied = Deserialize(reader) };
                        if (stream.Position != stream.Length) throw new InvalidDataException();
                        return lease;
                    }
                }
                finally { Array.Clear(plain, 0, plain.Length); }
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException("代理恢复记录无法解密，请使用原 Windows 账户恢复。");
            }
        }

        private static class WinInet
        {
            private const int ConnectionOptions = 75, SettingsChanged = 39, Refresh = 37;
            private const int Flags = 1, ProxyServer = 2, ProxyBypass = 3, AutoUrl = 4, FlagsUI = 10;

            // The union also contains a FILETIME. On x86 it is 8 bytes with 4-byte alignment.
            [StructLayout(LayoutKind.Explicit, Size = 8)]
            private struct Value
            {
                [FieldOffset(0)] internal int Number;
                [FieldOffset(0)] internal IntPtr Pointer;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct Option { internal int Id; internal Value Data; }
            [StructLayout(LayoutKind.Sequential)]
            private struct Options
            {
                internal int Size;
                internal IntPtr Connection;
                internal int Count, Error;
                internal IntPtr Items;
            }

            [DllImport("wininet.dll", ExactSpelling = true, SetLastError = true)]
            private static extern bool InternetQueryOptionW(IntPtr handle, int id, ref Options data, ref int size);
            [DllImport("wininet.dll", ExactSpelling = true, SetLastError = true)]
            private static extern bool InternetSetOptionW(IntPtr handle, int id, ref Options data, int size);
            [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", ExactSpelling = true, SetLastError = true)]
            private static extern bool Notify(IntPtr handle, int id, IntPtr data, int size);
            [DllImport("kernel32.dll", ExactSpelling = true)]
            private static extern IntPtr GlobalFree(IntPtr value);

            internal static void EnsurePerUser()
            {
                const string policy = @"Software\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
                const string panel = @"Software\Policies\Microsoft\Internet Explorer\Control Panel";
                var views = Environment.Is64BitOperatingSystem
                    ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                    : new[] { RegistryView.Registry32 };
                foreach (var view in views)
                foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var settings = root.OpenSubKey(policy, false))
                using (var controls = root.OpenSubKey(panel, false))
                {
                    if ((settings != null && (!Object.Equals(settings.GetValue("ProxySettingsPerUser", 1), 1) ||
                        settings.GetValue("ProxyServer") != null || settings.GetValue("ProxyEnable") != null ||
                        settings.GetValue("AutoConfigURL") != null || settings.GetValue("ProxyOverride") != null)) ||
                        (controls != null && (!Object.Equals(controls.GetValue("Proxy", 0), 0) ||
                         !Object.Equals(controls.GetValue("Autoconfig", 0), 0))))
                        throw new InvalidOperationException("系统代理由管理员策略控制，无法自动切换。");
                }
            }

            private static InvalidOperationException Failure(string action)
            {
                return new InvalidOperationException(action + "失败，Windows 错误码 " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + "。");
            }

            private static void Transfer(Option[] items, bool write)
            {
                var pinned = GCHandle.Alloc(items, GCHandleType.Pinned);
                try
                {
                    int length = Marshal.SizeOf(typeof(Options));
                    var list = new Options { Size = length, Count = items.Length, Items = pinned.AddrOfPinnedObject() };
                    bool ok = write ? InternetSetOptionW(IntPtr.Zero, ConnectionOptions, ref list, length)
                                    : InternetQueryOptionW(IntPtr.Zero, ConnectionOptions, ref list, ref length);
                    if (!ok) throw Failure(write ? "写入当前用户代理设置" : "读取当前用户代理设置");
                }
                finally { pinned.Free(); }
            }

            private static string Text(Option item)
            {
                return Marshal.PtrToStringUni(item.Data.Pointer) ?? String.Empty;
            }

            internal static Settings Read()
            {
                var items = new[] { new Option { Id = FlagsUI }, new Option { Id = ProxyServer },
                                    new Option { Id = AutoUrl } };
                try
                {
                    Transfer(items, false);
                    return new Settings { Flags = items[0].Data.Number, Server = Text(items[1]),
                                          Bypass = ReadExclusions(), Pac = Text(items[2]) };
                }
                finally
                {
                    for (int i = 1; i < items.Length; i++)
                        if (items[i].Data.Pointer != IntPtr.Zero) GlobalFree(items[i].Data.Pointer);
                }
            }

            private static string ReadExclusions()
            {
                using (var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false))
                {
                    if (key==null) throw new InvalidOperationException("无法读取当前用户代理例外。");
                    object value=key.GetValue("ProxyOverride", "", RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (!(value is string)) throw new InvalidOperationException("代理例外格式无法安全还原。");
                    return (string)value;
                }
            }

            internal static void Write(Settings value)
            {
                // Do not write a PAC URL. A disabled, saved script remains intact throughout.
                bool changeBypass=ReadExclusions()!=value.Bypass;
                var items = new Option[changeBypass ? 3 : 2];
                items[0].Id=Flags;
                items[1].Id=ProxyServer;
                try
                {
                    items[0].Data.Number = value.Flags;
                    items[1].Data.Pointer = Marshal.StringToHGlobalUni(value.Server);
                    if (changeBypass)
                    {
                        items[2].Id=ProxyBypass;
                        items[2].Data.Pointer = Marshal.StringToHGlobalUni(value.Bypass);
                    }
                    Transfer(items, true);
                    if (!Notify(IntPtr.Zero, SettingsChanged, IntPtr.Zero, 0) ||
                        !Notify(IntPtr.Zero, Refresh, IntPtr.Zero, 0))
                        throw Failure("刷新系统代理设置");
                }
                finally
                {
                    Marshal.FreeHGlobal(items[1].Data.Pointer);
                    if (changeBypass) Marshal.FreeHGlobal(items[2].Data.Pointer);
                }
            }
        }
    }
}
