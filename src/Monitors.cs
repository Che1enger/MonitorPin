using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace MonitorPin
{
    internal class MonitorInfo
    {
        /// <summary>Постоянный идентификатор: не меняется после перезагрузки, в отличие от \\.\DISPLAY1.</summary>
        public string Id { get; set; }
        public string Name { get; set; }
        public string Device { get; set; }
        public int Number { get; set; }
        public bool Primary { get; set; }
        public bool Connected { get; set; }
        public Native.RECT Bounds { get; set; }
        public Native.RECT Work { get; set; }

        public string Resolution { get { return Bounds.Width + " × " + Bounds.Height; } }

        public override string ToString()
        {
            if (!Connected) return "Отключён: " + Name;
            return Number + " · " + Name;
        }
    }

    internal static class Monitors
    {
        /// <summary>Подключённые мониторы, пронумерованные слева направо.</summary>
        public static List<MonitorInfo> GetAll()
        {
            var names = ReadNames();
            var list = new List<MonitorInfo>();
            Native.MonitorEnumProc cb = delegate(IntPtr h, IntPtr hdc, ref Native.RECT rc, IntPtr l)
            {
                var mi = new Native.MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (!Native.GetMonitorInfo(h, ref mi)) return true;

                Native.TARGET_NAME t;
                bool known = names.TryGetValue(mi.szDevice, out t);
                list.Add(new MonitorInfo
                {
                    Device = mi.szDevice,
                    Id = known && !string.IsNullOrEmpty(t.path) ? t.path : mi.szDevice,
                    Name = known && !string.IsNullOrEmpty(t.friendly) ? t.friendly : "Монитор",
                    Bounds = mi.rcMonitor,
                    Work = mi.rcWork,
                    Primary = (mi.dwFlags & 1) != 0,
                    Connected = true
                });
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            GC.KeepAlive(cb);

            list = list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
            for (int i = 0; i < list.Count; i++) list[i].Number = i + 1;
            return list;
        }

        /// <summary>
        /// Ищет сохранённый монитор. Если его переткнули в другой порт, путь меняется,
        /// поэтому запасной вариант - совпадение модели, но только когда такая модель одна.
        /// </summary>
        public static MonitorInfo Find(List<MonitorInfo> all, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var exact = all.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            string model = Model(id);
            if (model == null) return null;
            var same = all.Where(m => Model(m.Id) == model).ToList();
            return same.Count == 1 ? same[0] : null;
        }

        // \\?\DISPLAY#GSM5B7F#5&1234&0&UID4352#{...}  ->  GSM5B7F
        static string Model(string id)
        {
            var parts = id.Split('#');
            return parts.Length >= 3 ? parts[1].ToUpperInvariant() : null;
        }

        public static string DeviceOf(IntPtr hwnd)
        {
            var mi = new Native.MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
            IntPtr h = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
            return Native.GetMonitorInfo(h, ref mi) ? mi.szDevice : "";
        }

        static Dictionary<string, Native.TARGET_NAME> ReadNames()
        {
            var result = new Dictionary<string, Native.TARGET_NAME>(StringComparer.OrdinalIgnoreCase);
            const uint activeOnly = 2;
            uint np, nm;
            if (Native.GetDisplayConfigBufferSizes(activeOnly, out np, out nm) != 0) return result;
            var paths = new Native.PATH_INFO[np];
            var modes = new Native.MODE_INFO[nm];
            if (Native.QueryDisplayConfig(activeOnly, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return result;

            for (int i = 0; i < np; i++)
            {
                var src = new Native.SOURCE_NAME();
                src.type = 1;
                src.size = (uint)Marshal.SizeOf(typeof(Native.SOURCE_NAME));
                src.adapter = paths[i].srcAdapter;
                src.id = paths[i].srcId;
                var dst = new Native.TARGET_NAME();
                dst.type = 2;
                dst.size = (uint)Marshal.SizeOf(typeof(Native.TARGET_NAME));
                dst.adapter = paths[i].dstAdapter;
                dst.id = paths[i].dstId;
                if (Native.DisplayConfigGetDeviceInfo(ref src) == 0 && Native.DisplayConfigGetDeviceInfo(ref dst) == 0
                    && !result.ContainsKey(src.gdiName))
                    result.Add(src.gdiName, dst);
            }
            return result;
        }
    }
}
