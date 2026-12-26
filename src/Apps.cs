using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorPin
{
    /// <summary>Какому приложению принадлежит окно.</summary>
    internal class AppIdentity
    {
        public string Exe = "";
        public string Aumid = "";
        public string ExeKey { get { return MakeKey(Exe); } }

        /// <summary>Веб-приложение (PWA): exe у него общий с браузером, отличает только идентификатор.</summary>
        public bool IsWebApp { get { return Aumid.IndexOf("_crx_", StringComparison.OrdinalIgnoreCase) >= 0; } }

        /// <summary>
        /// Путь без номера версии, чтобы правило переживало обновления:
        /// Discord лежит в app-1.0.9001, приложения из Store - в папке с версией в имени.
        /// </summary>
        public static string MakeKey(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return "";
            string s = exe.ToLowerInvariant();
            s = Regex.Replace(s, @"\\app-\d+(\.\d+)+(?=\\)", "");
            s = Regex.Replace(s, @"\\\d+(\.\d+)+(?=\\)", @"\*");
            if (s.Contains(@"\windowsapps\")) s = Regex.Replace(s, @"_\d+(\.\d+)+_", "_*_");
            return s;
        }

        /// <summary>null - если владельца окна пока нельзя определить.</summary>
        public static AppIdentity FromWindow(IntPtr hwnd)
        {
            int pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return null;

            string exe, aumid;
            if (!ReadProcess(pid, out exe, out aumid)) return null;
            string windowAumid = WindowAumid(hwnd);

            // Окна приложений из Store рисует общий процесс, настоящий владелец - дочернее окно.
            if (exe.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                int real = 0;
                Native.EnumWindowsProc cb = delegate(IntPtr child, IntPtr l)
                {
                    int cp;
                    Native.GetWindowThreadProcessId(child, out cp);
                    if (cp != 0 && cp != pid) { real = cp; return false; }
                    return true;
                };
                Native.EnumChildWindows(hwnd, cb, IntPtr.Zero);
                GC.KeepAlive(cb);
                string realExe = "", realAumid = "";
                if (real != 0) ReadProcess(real, out realExe, out realAumid);
                if (realAumid == "") realAumid = windowAumid;
                if (realExe == "" && realAumid == "") return null;
                return new AppIdentity { Exe = realExe, Aumid = realAumid };
            }

            // Окна Steam и похожих программ создаёт вспомогательный процесс (steamwebhelper.exe).
            string file = Path.GetFileName(exe).ToLowerInvariant();
            if (file.Contains("helper") || file.Contains("cefprocess"))
            {
                string owner = OwnerOfHelper(pid, exe);
                if (owner != null) exe = owner;
            }
            return new AppIdentity { Exe = exe, Aumid = aumid != "" ? aumid : windowAumid };
        }

        static string OwnerOfHelper(int pid, string exe)
        {
            for (int depth = 0; depth < 3; depth++)
            {
                pid = ParentOf(pid);
                string parentExe, unused;
                if (pid == 0 || !ReadProcess(pid, out parentExe, out unused)) return null;
                string dir = Path.GetDirectoryName(parentExe) + "\\";
                if (!exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return null;
                if (Path.GetFileName(parentExe).IndexOf("helper", StringComparison.OrdinalIgnoreCase) < 0) return parentExe;
            }
            return null;
        }

        static int ParentOf(int pid)
        {
            IntPtr p = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (p == IntPtr.Zero) return 0;
            try
            {
                var info = new Native.PROCESS_BASIC_INFORMATION();
                int ret;
                return Native.NtQueryInformationProcess(p, 0, ref info, Marshal.SizeOf(info), out ret) == 0
                    ? info.ParentProcessId.ToInt32() : 0;
            }
            finally { Native.CloseHandle(p); }
        }

        static bool ReadProcess(int pid, out string exe, out string aumid)
        {
            exe = ""; aumid = "";
            IntPtr p = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (p == IntPtr.Zero) return false;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                if (!Native.QueryFullProcessImageName(p, 0, sb, ref n)) return false;
                exe = sb.ToString();
                var id = new StringBuilder(512);
                n = id.Capacity;
                if (Native.GetApplicationUserModelId(p, ref n, id) == 0) aumid = id.ToString();
                return true;
            }
            finally { Native.CloseHandle(p); }
        }

        static string WindowAumid(IntPtr hwnd)
        {
            var iid = typeof(Native.IPropertyStore).GUID;
            Native.IPropertyStore store;
            if (Native.SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store == null) return "";
            try
            {
                var key = new Native.PROPERTYKEY();
                key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
                key.pid = 5;
                Native.PROPVARIANT v;
                if (store.GetValue(ref key, out v) != 0) return "";
                string s = v.vt == 31 && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : "";
                Native.PropVariantClear(ref v);
                return s ?? "";
            }
            finally { Marshal.ReleaseComObject(store); }
        }
    }

    /// <summary>Строка в окне выбора приложения.</summary>
    internal class AppEntry : INotifyPropertyChanged
    {
        public string Name { get; set; }
        public string Exe { get; set; }
        public string Aumid { get; set; }
        /// <summary>Чем запускать: путь к файлу или shell:AppsFolder\...</summary>
        public string Launch { get; set; }
        public string Group { get; set; }
        public string Subtitle { get; set; }

        ImageSource icon;
        public ImageSource Icon
        {
            get { return icon; }
            set { icon = value; if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Icon")); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public override string ToString() { return Name; }
    }

    internal static class Apps
    {
        public const string GroupOpen = "Открыты сейчас";
        public const string GroupInstalled = "Установленные";
        const string AppsFolder = @"shell:AppsFolder\";

        public static List<AppEntry> OpenNow()
        {
            var list = new List<AppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (IntPtr h in WindowInfo.AllCandidates())
            {
                var id = AppIdentity.FromWindow(h);
                if (id == null) continue;
                if (id.Exe != "" && string.Equals(id.Exe, Program.ExePath, StringComparison.OrdinalIgnoreCase)) continue;
                var e = FromIdentity(id);
                if (seen.Add(e.Name + "|" + e.Launch)) list.Add(e);
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        static AppEntry FromIdentity(AppIdentity id)
        {
            // У приложений из Store в идентификаторе есть "!", у веб-приложений - "_crx_".
            bool shellApp = id.Aumid.Contains("!") || id.IsWebApp;
            string launch = shellApp ? AppsFolder + id.Aumid : id.Exe;
            string name = shellApp ? ShellName(launch) : null;
            return new AppEntry
            {
                Name = string.IsNullOrEmpty(name) ? NameOfExe(id.Exe) : name,
                Exe = id.IsWebApp ? "" : id.Exe,
                Aumid = shellApp ? id.Aumid : "",
                Launch = launch,
                Subtitle = shellApp && id.Exe == "" ? "Приложение Microsoft Store" : id.Exe,
                Group = GroupOpen
            };
        }

        /// <summary>Всё, что есть в меню «Пуск». Вызывать из STA-потока.</summary>
        public static List<AppEntry> Installed()
        {
            var list = new List<AppEntry>();
            Type t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return list;
            dynamic shell = Activator.CreateInstance(t);
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) return list;
            foreach (dynamic item in folder.Items())
            {
                try
                {
                    string name = item.Name, path = item.Path;
                    string target = (item.ExtendedProperty("System.Link.TargetParsingPath") as string) ?? "";
                    string family = (item.ExtendedProperty("System.AppUserModel.PackageFamilyName") as string) ?? "";
                    string args = (item.ExtendedProperty("System.Link.Arguments") as string) ?? "";
                    var e = new AppEntry { Name = name, Launch = AppsFolder + path, Group = GroupInstalled, Exe = "", Aumid = "" };
                    if (family != "")
                    {
                        e.Aumid = path;
                        e.Subtitle = "Приложение Microsoft Store";
                    }
                    else if (path.IndexOf("_crx_", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        e.Aumid = path;
                        e.Subtitle = "Веб-приложение браузера";
                    }
                    else if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        string file = Path.GetFileName(target).ToLowerInvariant();
                        if (Regex.IsMatch(file, @"^(unins|uninst)") || Regex.IsMatch(name, "uninstall|удалить|деинсталл", RegexOptions.IgnoreCase)) continue;
                        e.Exe = ResolveUpdater(target, args);
                        e.Subtitle = e.Exe;
                    }
                    else continue;
                    list.Add(e);
                }
                catch (Exception) { /* битый ярлык - пропускаем */ }
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        /// <summary>Из файла, который указал пользователь (.exe или ярлык .lnk).</summary>
        public static AppEntry FromFile(string file)
        {
            string target = file, args = "";
            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                dynamic wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic link = wsh.CreateShortcut(file);
                target = link.TargetPath;
                args = link.Arguments;
            }
            if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            string exe = ResolveUpdater(target, args);
            return new AppEntry
            {
                Name = target == file ? NameOfExe(exe) : Path.GetFileNameWithoutExtension(file),
                Exe = exe,
                Aumid = "",
                Launch = file,
                Subtitle = exe
            };
        }

        // Ярлыки вида "Update.exe --processStart Slack.exe": окно откроет не Update.exe, а Slack.exe.
        static string ResolveUpdater(string target, string args)
        {
            if (!string.Equals(Path.GetFileName(target), "Update.exe", StringComparison.OrdinalIgnoreCase)) return target;
            var m = Regex.Match(args ?? "", "--processStart[ =]+\"?([^\" ]+\\.exe)", RegexOptions.IgnoreCase);
            return m.Success ? Path.Combine(Path.GetDirectoryName(target), m.Groups[1].Value) : target;
        }

        static string NameOfExe(string exe)
        {
            try
            {
                string d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
            catch (Exception) { }
            return Path.GetFileNameWithoutExtension(exe);
        }

        static string ShellName(string parsing)
        {
            var iid = typeof(Native.IShellItem).GUID;
            object o;
            if (Native.SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out o) != 0) return null;
            IntPtr p;
            ((Native.IShellItem)o).GetDisplayName(0, out p);
            string s = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return s;
        }

        static readonly Dictionary<string, ImageSource> iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource LoadIcon(string launch, string exe)
        {
            return IconFor(launch) ?? IconFor(exe);
        }

        static ImageSource IconFor(string parsing)
        {
            if (string.IsNullOrEmpty(parsing)) return null;
            lock (iconCache)
            {
                ImageSource cached;
                if (iconCache.TryGetValue(parsing, out cached)) return cached;
            }
            ImageSource img = null;
            var iid = typeof(Native.IShellItemImageFactory).GUID;
            object o;
            if (Native.SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out o) == 0)
            {
                var size = new Native.SIZE { cx = 48, cy = 48 };
                IntPtr hbm;
                const int iconOnly = 4;
                if (((Native.IShellItemImageFactory)o).GetImage(size, iconOnly, out hbm) == 0 && hbm != IntPtr.Zero)
                {
                    try
                    {
                        img = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        img.Freeze();
                    }
                    finally { Native.DeleteObject(hbm); }
                }
            }
            lock (iconCache) iconCache[parsing] = img;
            return img;
        }

        public static void Start(string launch)
        {
            if (launch.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                Process.Start("explorer.exe", launch);
            else
                Process.Start(new ProcessStartInfo(launch) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(launch) });
        }
    }
}
