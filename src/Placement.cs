using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MonitorPin
{
    internal enum PlaceMode { Keep, Maximized, Left, Right, Top, Bottom }

    internal class ModeOption
    {
        public PlaceMode Mode { get; set; }
        public string Title { get; set; }
        public override string ToString() { return Title; }

        public static readonly ModeOption[] All =
        {
            new ModeOption { Mode = PlaceMode.Keep, Title = "Как обычно" },
            new ModeOption { Mode = PlaceMode.Maximized, Title = "На весь экран" },
            new ModeOption { Mode = PlaceMode.Left, Title = "Левая половина" },
            new ModeOption { Mode = PlaceMode.Right, Title = "Правая половина" },
            new ModeOption { Mode = PlaceMode.Top, Title = "Верхняя половина" },
            new ModeOption { Mode = PlaceMode.Bottom, Title = "Нижняя половина" }
        };
    }

    internal static class WindowInfo
    {
        static readonly HashSet<string> shellClasses = new HashSet<string>
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "ForegroundStaging"
        };

        /// <summary>Обычное окно приложения, а не подсказка, меню или часть системы.</summary>
        public static bool IsCandidate(IntPtr h)
        {
            return Native.IsWindowVisible(h) && !Native.IsCloaked(h) && LooksLikeAppWindow(h);
        }

        public static bool LooksLikeAppWindow(IntPtr h)
        {
            if ((Native.Style(h) & Native.WS_CHILD) != 0) return false;
            long ex = Native.ExStyle(h);
            bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
            if (!appWindow)
            {
                if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
                // Диалоги видимого окна не трогаем, они должны оставаться рядом с ним.
                IntPtr owner = Native.GetWindow(h, Native.GW_OWNER);
                if (owner != IntPtr.Zero && Native.IsWindowVisible(owner))
                {
                    Native.RECT o;
                    if (Native.GetWindowRect(owner, out o) && o.Width > 0 && o.Height > 0) return false;
                }
            }
            Native.RECT r;
            // У свёрнутого окна размер условный, по нему судить нельзя.
            if (!Native.IsIconic(h) && (!Native.GetWindowRect(h, out r) || r.Width < 60 || r.Height < 30)) return false;
            return !IsShell(h);
        }

        public static bool IsShell(IntPtr h) { return shellClasses.Contains(Native.ClassName(h)); }

        public static List<IntPtr> AllCandidates()
        {
            var list = new List<IntPtr>();
            Native.EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                if (IsCandidate(h)) list.Add(h);
                return true;
            };
            Native.EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return list;
        }
    }

    internal static class Placer
    {
        const uint MoveFlags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        public const int AccessDenied = 5;

        public static bool IsOn(IntPtr h, MonitorInfo m)
        {
            return string.Equals(Monitors.DeviceOf(h), m.Device, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Сдвигает ещё не показанное окно на нужный монитор, чтобы оно не мелькнуло на чужом.
        /// </summary>
        public static void PreMove(IntPtr h, MonitorInfo m)
        {
            Native.RECT r;
            if (Native.IsWindowVisible(h) || IsOn(h, m) || !Native.GetWindowRect(h, out r) || CoversItsMonitor(h, r)) return;
            var d = Center(r, m.Work, true);
            Native.SetWindowPos(h, IntPtr.Zero, d.Left, d.Top, 0, 0, MoveFlags | Native.SWP_NOSIZE | Native.SWP_ASYNCWINDOWPOS);
        }

        /// <summary>Ставит окно на монитор. Возвращает код ошибки Windows, 0 - всё в порядке.</summary>
        public static int Apply(IntPtr h, MonitorInfo m, PlaceMode mode)
        {
            long style = Native.Style(h);
            bool resizable = (style & Native.WS_THICKFRAME) != 0;
            bool canMaximize = (style & Native.WS_MAXIMIZEBOX) != 0;
            if (Native.IsIconic(h)) return ApplyMinimized(h, m, mode, resizable, canMaximize);

            bool zoomed = Native.IsZoomed(h);
            bool onTarget = IsOn(h, m);
            Native.RECT cur;
            Native.GetWindowRect(h, out cur);

            // Игра или видео во весь экран без рамки: переносим, сохраняя полный экран.
            if (!zoomed && (style & Native.WS_CAPTION) != Native.WS_CAPTION && CoversItsMonitor(h, cur))
                return onTarget ? 0 : Move(h, m.Bounds, false);

            if (mode == PlaceMode.Maximized ? canMaximize || zoomed : mode == PlaceMode.Keep && zoomed)
            {
                // Приложение могло сдвинуть уже развёрнутое окно - тогда разворачиваем его заново.
                bool shifted = IsShifted(h, m);
                if (zoomed && onTarget && !shifted) return 0;
                if (!onTarget || shifted)
                {
                    if (zoomed)
                    {
                        Native.ShowWindow(h, Native.SW_SHOWNOACTIVATE);
                        Native.GetWindowRect(h, out cur);
                    }
                    int err = Move(h, Center(cur, m.Work, resizable), !resizable);
                    if (err != 0) return err;
                }
                Native.ShowWindow(h, Native.SW_MAXIMIZE);
                return 0;
            }

            bool half = mode != PlaceMode.Keep && mode != PlaceMode.Maximized;
            if (!half && onTarget) return 0;
            if (zoomed)
            {
                Native.ShowWindow(h, Native.SW_SHOWNOACTIVATE);
                Native.GetWindowRect(h, out cur);
            }
            if (!half) return Move(h, Center(cur, m.Work, resizable), !resizable);

            var area = Half(m.Work, mode);
            if (!resizable) return Move(h, Center(cur, area, false), true);
            if (!onTarget)
            {
                int err = Move(h, Center(cur, m.Work, true), false);
                if (err != 0) return err;
            }
            var dest = AddShadow(h, area);
            Native.GetWindowRect(h, out cur);
            return cur.Same(dest) ? 0 : Move(h, dest, false);
        }

        /// <summary>Окно развёрнуто, но стоит не по краям монитора.</summary>
        public static bool IsShifted(IntPtr h, MonitorInfo m)
        {
            Native.RECT r;
            return Native.IsZoomed(h) && Native.GetWindowRect(h, out r)
                && (Math.Abs(r.Left - m.Work.Left) > 20 || Math.Abs(r.Top - m.Work.Top) > 20);
        }

        static int ApplyMinimized(IntPtr h, MonitorInfo m, PlaceMode mode, bool resizable, bool canMaximize)
        {
            var p = new Native.WINDOWPLACEMENT();
            p.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
            if (!Native.GetWindowPlacement(h, ref p)) return 0;
            bool half = mode != PlaceMode.Keep && mode != PlaceMode.Maximized;
            p.rcNormal = half && resizable ? Half(m.Work, mode) : Center(p.rcNormal, m.Work, resizable);
            if (mode == PlaceMode.Maximized && canMaximize) p.flags |= Native.WPF_RESTORETOMAXIMIZED;
            return Native.SetWindowPlacement(h, ref p) ? 0 : Marshal.GetLastWin32Error();
        }

        static int Move(IntPtr h, Native.RECT d, bool keepSize)
        {
            uint flags = MoveFlags | (keepSize ? Native.SWP_NOSIZE : 0);
            if (!Native.SetWindowPos(h, IntPtr.Zero, d.Left, d.Top, d.Width, d.Height, flags)) return Marshal.GetLastWin32Error();
            // При разном масштабе мониторов окно само меняет размер при переезде, поэтому задаём его ещё раз.
            Native.RECT now;
            if (!keepSize && Native.GetWindowRect(h, out now) && !now.Same(d))
                Native.SetWindowPos(h, IntPtr.Zero, d.Left, d.Top, d.Width, d.Height, flags);
            return 0;
        }

        public static Native.RECT Center(Native.RECT cur, Native.RECT area, bool shrink)
        {
            int w = shrink ? Math.Min(cur.Width, area.Width) : cur.Width;
            int h = shrink ? Math.Min(cur.Height, area.Height) : cur.Height;
            int x = area.Left + Math.Max(0, (area.Width - w) / 2);
            int y = area.Top + Math.Max(0, (area.Height - h) / 2);
            return new Native.RECT(x, y, x + w, y + h);
        }

        public static Native.RECT Half(Native.RECT a, PlaceMode mode)
        {
            int cx = a.Left + a.Width / 2, cy = a.Top + a.Height / 2;
            switch (mode)
            {
                case PlaceMode.Left: return new Native.RECT(a.Left, a.Top, cx, a.Bottom);
                case PlaceMode.Right: return new Native.RECT(cx, a.Top, a.Right, a.Bottom);
                case PlaceMode.Top: return new Native.RECT(a.Left, a.Top, a.Right, cy);
                default: return new Native.RECT(a.Left, cy, a.Right, a.Bottom);
            }
        }

        // У окон Windows 10/11 есть невидимая рамка; без поправки между половинами остаётся щель.
        static Native.RECT AddShadow(IntPtr h, Native.RECT d)
        {
            Native.RECT full, seen;
            if (!Native.GetWindowRect(h, out full)) return d;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out seen, 16) != 0) return d;
            return new Native.RECT(d.Left - (seen.Left - full.Left), d.Top - (seen.Top - full.Top),
                d.Right + (full.Right - seen.Right), d.Bottom + (full.Bottom - seen.Bottom));
        }

        static bool CoversItsMonitor(IntPtr h, Native.RECT r)
        {
            var mi = new Native.MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
            return Native.GetMonitorInfo(Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST), ref mi) && mi.rcMonitor.Same(r);
        }
    }
}
