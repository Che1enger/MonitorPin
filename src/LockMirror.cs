using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorPin
{
    /// <summary>
    /// Пока компьютер заблокирован, показывает экран входа на всех мониторах.
    /// Сама Windows рисует его только на главном, остальные остаются чёрными, поэтому
    /// на время блокировки включаем дублирование, а потом возвращаем экраны и окна на места.
    /// </summary>
    internal class LockMirror
    {
        class SavedWindow
        {
            public IntPtr Handle;
            public Native.RECT Rect;
            public bool Zoomed, Iconic;
            public Native.WINDOWPLACEMENT Placement;
        }

        class Displays
        {
            public Native.PATH_INFO[] Paths;
            public Native.MODE_INFO[] Modes;
            /// <summary>Сколько разных картинок показывают мониторы: при дублировании - одна.</summary>
            public int Pictures
            {
                get { return Paths.Select(p => p.srcAdapter.Low + ":" + p.srcAdapter.High + ":" + p.srcId).Distinct().Count(); }
            }
        }

        readonly Watcher watcher;
        readonly Log log;
        readonly string marker;
        readonly object gate = new object();
        Task queue = Task.FromResult(0);
        volatile bool locked;

        // Состояние ниже меняется только внутри очереди.
        bool mirrored, viaDatabase;
        Displays before;
        List<SavedWindow> windows = new List<SavedWindow>();

        public volatile bool Enabled;

        /// <summary>Код ошибки Windows, 0 - экран был показан везде.</summary>
        public event Action<int> Finished;

        public LockMirror(Watcher watcher, Log log, string folder)
        {
            this.watcher = watcher;
            this.log = log;
            marker = Path.Combine(folder, "mirror.active");
        }

        public void Lock()
        {
            locked = true;
            log.Write(Enabled ? "lock: mirroring" : "lock: the option is off, nothing to do");
            if (Enabled) Enqueue(Enter);
        }

        public void Unlock()
        {
            locked = false;
            Enqueue(Leave);
        }

        /// <summary>Выключение компьютера или выход из программы: ждать очереди некогда.</summary>
        public void RestoreNow()
        {
            if (mirrored) RestoreDisplays();
        }

        /// <summary>Если в прошлый раз программа завершилась посреди блокировки, убирает оставшееся дублирование.</summary>
        public void Recover()
        {
            if (!File.Exists(marker)) return;
            Enqueue(delegate
            {
                viaDatabase = File.ReadAllText(marker) == "database";
                var now = Query();
                if (now != null && now.Paths.Length > 1 && now.Pictures == 1) RestoreDisplays();
                File.Delete(marker);
            });
        }

        void Enqueue(Action a)
        {
            lock (gate)
                queue = queue.ContinueWith(delegate
                {
                    try { a(); }
                    catch (Exception e) { log.Write("mirror: " + e); }
                });
        }

        void Enter()
        {
            if (mirrored) return;
            before = Query();
            if (before == null || before.Pictures < 2)
            {
                log.Write("lock: nothing to mirror, " + Describe(before));
                return;
            }
            windows = SaveWindows();

            const int notTried = -1;
            int error = notTried;
            viaDatabase = false;
            File.WriteAllText(marker, "temporary");
            // Сразу после блокировки Windows может ещё не пускать к экранам, поэтому пробуем несколько раз.
            for (int i = 0; i < 12 && locked; i++)
            {
                error = Mirror(before);
                if (error == 0) break;
                Thread.Sleep(400);
            }
            if (error != 0 && locked)
            {
                log.Write("mirror: own configuration failed, error " + error + "; trying the system one");
                viaDatabase = true;
                File.WriteAllText(marker, "database");
                error = Native.SetDisplayConfig(0, null, 0, null, Native.SDC_APPLY | Native.SDC_TOPOLOGY_CLONE);
            }
            mirrored = error == 0;
            if (!mirrored) File.Delete(marker);
            log.Write("lock: mirror result " + error + ", " + Describe(Query()) + ", windows saved " + windows.Count);
            if (error != notTried) Raise(error);
        }

        void Leave()
        {
            if (!mirrored) return;
            int error = RestoreDisplays();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Displays now;
            while (((now = Query()) == null || now.Pictures != before.Pictures) && clock.ElapsedMilliseconds < 5000) Thread.Sleep(100);
            mirrored = false;
            File.Delete(marker);

            // Windows и сами приложения ещё какое-то время двигают окна, поэтому проверяем несколько раз.
            int moved = 0;
            foreach (int delay in new[] { 150, 600, 1200 })
            {
                Thread.Sleep(delay);
                if (locked) return;
                moved += windows.Count(Restore);
            }
            log.Write("unlock: restore result " + error + ", " + Describe(Query()) + ", window moves " + moved);
            // Приложения, которые запустились за время блокировки, своего монитора ещё не видели.
            watcher.SetMonitors(Monitors.GetAll());
            watcher.PlaceOpen(null, new HashSet<IntPtr>(windows.Select(w => w.Handle)));
        }

        // ---- Экраны ----

        static Displays Query()
        {
            const uint activeOnly = 2;
            for (int i = 0; i < 5; i++)
            {
                uint np, nm;
                if (Native.GetDisplayConfigBufferSizes(activeOnly, out np, out nm) != 0) return null;
                var paths = new Native.PATH_INFO[np];
                var modes = new Native.MODE_INFO[nm];
                if (Native.QueryDisplayConfig(activeOnly, ref np, paths, ref nm, modes, IntPtr.Zero) == 0)
                    return new Displays { Paths = paths.Take((int)np).ToArray(), Modes = modes.Take((int)nm).ToArray() };
                Thread.Sleep(50); // конфигурация поменялась между двумя вызовами
            }
            return null;
        }

        /// <summary>
        /// Направляет картинку главного монитора на все мониторы той же видеокарты.
        /// Поворот у каждого остаётся своим, иначе на вертикальном мониторе всё лежало бы на боку.
        /// В базу Windows ничего не пишем: после перезагрузки экраны сами вернутся к обычному виду.
        /// </summary>
        static int Mirror(Displays d)
        {
            int main = Array.FindIndex(d.Paths, p => p.srcMode < d.Modes.Length && d.Modes[p.srcMode].x == 0 && d.Modes[p.srcMode].y == 0);
            if (main < 0) main = 0;
            var paths = (Native.PATH_INFO[])d.Paths.Clone();
            var modes = new List<Native.MODE_INFO>();
            const uint noMode = 0xffffffff, preferredScaling = 128;
            var source = d.Paths[main];
            modes.Add(d.Modes[source.srcMode]);
            for (int i = 0; i < paths.Length; i++)
            {
                bool sameCard = paths[i].dstAdapter.Low == source.dstAdapter.Low && paths[i].dstAdapter.High == source.dstAdapter.High;
                if (!sameCard)
                {
                    modes.Add(d.Modes[paths[i].srcMode]);
                    paths[i].srcMode = (uint)modes.Count - 1;
                    paths[i].dstMode = noMode;
                    continue;
                }
                paths[i].srcAdapter = source.srcAdapter;
                paths[i].srcId = source.srcId;
                paths[i].srcMode = 0;
                paths[i].dstMode = noMode;
                paths[i].dstScaling = preferredScaling;
                paths[i].dstRateNum = paths[i].dstRateDen = paths[i].dstScan = 0;
            }
            return Native.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Count, modes.ToArray(),
                Native.SDC_APPLY | Native.SDC_USE_SUPPLIED | Native.SDC_ALLOW_CHANGES);
        }

        int RestoreDisplays()
        {
            // Последняя сохранённая конфигурация - обычная, с которой пользователь и работает.
            uint wanted = viaDatabase ? Native.SDC_TOPOLOGY_EXTEND : Native.SDC_USE_DATABASE_CURRENT;
            int error = Native.SetDisplayConfig(0, null, 0, null, Native.SDC_APPLY | wanted);
            var now = Query();
            if (error == 0 && now != null && now.Pictures > 1) return 0;

            log.Write("mirror: first restore gave " + error + ", " + Describe(now));
            error = Native.SetDisplayConfig(0, null, 0, null, Native.SDC_APPLY | Native.SDC_TOPOLOGY_EXTEND);
            now = Query();
            if (before == null || (error == 0 && now != null && now.Pictures > 1)) return error;
            return Native.SetDisplayConfig((uint)before.Paths.Length, before.Paths, (uint)before.Modes.Length, before.Modes,
                Native.SDC_APPLY | Native.SDC_USE_SUPPLIED | Native.SDC_ALLOW_CHANGES);
        }

        static string Describe(Displays d)
        {
            if (d == null) return "displays unknown";
            return d.Paths.Length + " monitors, " + d.Pictures + " pictures: " + string.Join("; ", d.Paths.Select(p =>
                (p.srcMode < d.Modes.Length ? d.Modes[p.srcMode].w + "x" + d.Modes[p.srcMode].h : "?") + " rotation " + p.dstRotation));
        }

        // ---- Окна ----

        static List<SavedWindow> SaveWindows()
        {
            var list = new List<SavedWindow>();
            Native.EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                Native.RECT r;
                if (!Native.IsWindowVisible(h) || WindowInfo.IsShell(h) || !Native.GetWindowRect(h, out r)) return true;
                if (r.Width <= 0 || r.Height <= 0) return true;
                var w = new SavedWindow { Handle = h, Rect = r, Zoomed = Native.IsZoomed(h), Iconic = Native.IsIconic(h) };
                w.Placement.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                if (Native.GetWindowPlacement(h, ref w.Placement)) list.Add(w);
                return true;
            };
            Native.EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return list;
        }

        /// <summary>true - окно пришлось двигать.</summary>
        static bool Restore(SavedWindow s)
        {
            IntPtr h = s.Handle;
            // Зависшее окно заставило бы ждать и нас.
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsHungAppWindow(h)) return false;

            if (Native.IsIconic(h))
            {
                var p = new Native.WINDOWPLACEMENT();
                p.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                if (!s.Iconic || !Native.GetWindowPlacement(h, ref p) || p.rcNormal.Same(s.Placement.rcNormal)) return false;
                p = s.Placement;
                p.showCmd = Native.SW_SHOWMINNOACTIVE;
                return Native.SetWindowPlacement(h, ref p);
            }
            if (s.Iconic) return false;

            Native.RECT now;
            bool zoomed = Native.IsZoomed(h);
            if (!Native.GetWindowRect(h, out now) || (now.Same(s.Rect) && zoomed == s.Zoomed)) return false;

            if (zoomed) Native.ShowWindow(h, Native.SW_SHOWNOACTIVATE);
            var d = s.Rect;
            if (s.Zoomed)
            {
                // Развёрнутое окно разворачивается на том мониторе, где стоит его обычный прямоугольник.
                d = s.Placement.rcNormal;
                int cx = (d.Left + d.Right) / 2, cy = (d.Top + d.Bottom) / 2;
                bool sameMonitor = cx >= s.Rect.Left && cx < s.Rect.Right && cy >= s.Rect.Top && cy < s.Rect.Bottom;
                if (!sameMonitor) d = Placer.Center(d, s.Rect, true);
            }
            const uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
            Native.SetWindowPos(h, IntPtr.Zero, d.Left, d.Top, d.Width, d.Height, flags);
            Native.SetWindowPos(h, IntPtr.Zero, d.Left, d.Top, d.Width, d.Height, flags); // ещё раз - если у мониторов разный масштаб
            if (s.Zoomed)
            {
                IntPtr active = Native.GetForegroundWindow();
                Native.ShowWindow(h, Native.SW_MAXIMIZE);
                if (active != IntPtr.Zero && active != h) Native.SetForegroundWindow(active);
            }
            return true;
        }

        void Raise(int error)
        {
            var e = Finished;
            if (e != null) e(error);
        }
    }

    /// <summary>Короткий журнал рядом с правилами: по нему видно, что произошло, пока экран был заблокирован.</summary>
    internal class Log
    {
        readonly string path;
        public Log(string path) { this.path = path; }

        public void Write(string line)
        {
            lock (this)
            {
                try
                {
                    var file = new FileInfo(path);
                    if (file.Exists && file.Length > 100000) file.Delete();
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + line + Environment.NewLine);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
