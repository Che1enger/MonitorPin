using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MonitorPin
{
    /// <summary>
    /// Следит за появлением окон во всей системе и переносит их по правилам.
    /// Поэтому не важно, откуда запустили приложение: из «Пуска», с панели задач или из автозагрузки.
    /// </summary>
    internal class Watcher
    {
        // Всё, что приложение открыло за это время после первого окна, считается его запуском
        // (заставка, окно входа, затем главное окно).
        static readonly TimeSpan StartupPeriod = TimeSpan.FromSeconds(30);

        // Многие программы сами восстанавливают старое положение уже после появления окна.
        // Первые секунды часто проверяем и при необходимости возвращаем окно на место.
        const int CheckEveryMs = 50, CheckForMs = 3200;

        readonly object gate = new object();
        readonly Dictionary<IntPtr, DateTime> seen = new Dictionary<IntPtr, DateTime>();
        readonly Dictionary<Rule, DateTime> forced = new Dictionary<Rule, DateTime>();
        volatile Rule[] rules = new Rule[0];
        volatile List<MonitorInfo> monitors = new List<MonitorInfo>();
        Dispatcher dispatcher;
        Native.WinEventProc proc; // ссылка, чтобы сборщик мусора не убрал обработчик

        /// <summary>Правило, монитор, код ошибки (0 - успешно).</summary>
        public event Action<Rule, MonitorInfo, int> Placed;

        public void SetRules(IEnumerable<Rule> r) { rules = r.ToArray(); }
        public void SetMonitors(List<MonitorInfo> m) { monitors = m; }

        public void Start(bool placeExisting)
        {
            // Окна, открытые до нас, запоминаем и сами не двигаем.
            foreach (IntPtr h in WindowInfo.AllCandidates()) seen[h] = DateTime.MinValue;
            if (placeExisting) Task.Run(() => PlaceOpen(null));

            var t = new Thread(Loop);
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public void Stop()
        {
            if (dispatcher != null) dispatcher.InvokeShutdown();
        }

        void Loop()
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            proc = OnEvent;
            const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
            IntPtr a = Native.SetWinEventHook(Native.EVENT_OBJECT_CREATE, Native.EVENT_OBJECT_SHOW, IntPtr.Zero, proc, 0, 0, flags);
            IntPtr b = Native.SetWinEventHook(Native.EVENT_OBJECT_UNCLOAKED, Native.EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, proc, 0, 0, flags);
            Dispatcher.Run();
            Native.UnhookWinEvent(a);
            Native.UnhookWinEvent(b);
        }

        void OnEvent(IntPtr hook, uint evt, IntPtr h, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || idChild != 0 || h == IntPtr.Zero) return;
            if (evt == Native.EVENT_OBJECT_DESTROY)
            {
                lock (gate) seen.Remove(h);
                return;
            }
            if (Native.GetAncestor(h, Native.GA_ROOT) != h) return;

            if (evt == Native.EVENT_OBJECT_CREATE)
            {
                if ((Native.Style(h) & (Native.WS_CAPTION | Native.WS_THICKFRAME)) != 0 && WindowInfo.LooksLikeAppWindow(h))
                    Task.Run(() => BeforeShown(h));
                return;
            }
            if (WindowInfo.IsCandidate(h)) Appeared(h);
            else if (Native.IsWindowVisible(h) && WindowInfo.LooksLikeAppWindow(h)) Recheck(h);
        }

        // Окно видимо, но пока скрыто композитором - так открываются приложения из Store.
        async void Recheck(IntPtr h)
        {
            foreach (int delay in new[] { 200, 600, 1500 })
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (!Native.IsWindow(h)) return;
                if (WindowInfo.IsCandidate(h)) { Appeared(h); return; }
            }
        }

        void Appeared(IntPtr h)
        {
            bool known;
            lock (gate)
            {
                known = seen.ContainsKey(h);
                if (!known) seen[h] = DateTime.UtcNow;
                if (known && forced.Count == 0) return;
            }
            Task.Run(() => Handle(h, known));
        }

        async Task BeforeShown(IntPtr h)
        {
            var id = AppIdentity.FromWindow(h);
            var rule = id == null ? null : FindRule(id);
            await Task.Yield();
            if (rule == null || !(IsForced(rule) || IsStarting(rule, h))) return;
            var target = Monitors.Find(monitors, rule.MonitorId);
            if (target != null) Placer.PreMove(h, target);
        }

        async Task Handle(IntPtr h, bool known)
        {
            AppIdentity id = null;
            for (int i = 0; i < 10 && id == null; i++)
            {
                if (i > 0) await Task.Delay(150).ConfigureAwait(false);
                if (!Native.IsWindow(h)) return;
                id = AppIdentity.FromWindow(h);
            }
            var rule = id == null ? null : FindRule(id);
            if (rule == null) return;
            if (!IsForced(rule) && (known || !IsStarting(rule, h))) return;
            var target = Monitors.Find(monitors, rule.MonitorId);
            if (target == null) return;

            Native.RECT last = new Native.RECT();
            bool lastZoomed = false, first = true;
            int retries = 6;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < CheckForMs)
            {
                if (!Native.IsWindow(h) || !Native.IsWindowVisible(h)) return;
                if (Native.IsBeingDragged(h)) return;
                Native.RECT now;
                Native.GetWindowRect(h, out now);
                // Если окно никто не трогал после нас, повторять нечего.
                if (first || !now.Same(last) || Native.IsZoomed(h) != lastZoomed || (Placer.IsShifted(h, target) && retries-- > 0))
                {
                    int error = Placer.Apply(h, target, rule.Mode);
                    if (first || error != 0) Report(rule, target, error);
                    if (error != 0) return;
                    first = false;
                    Native.GetWindowRect(h, out last);
                    lastZoomed = Native.IsZoomed(h);
                }
                await Task.Delay(CheckEveryMs).ConfigureAwait(false);
            }
        }

        Rule FindRule(AppIdentity id)
        {
            return rules.FirstOrDefault(r => r.Enabled && r.Matches(id));
        }

        bool IsForced(Rule r)
        {
            lock (gate)
            {
                DateTime until;
                if (!forced.TryGetValue(r, out until)) return false;
                if (until > DateTime.UtcNow) return true;
                forced.Remove(r);
                return false;
            }
        }

        /// <summary>
        /// Приложение только запускается, а не открывает второе окно?
        /// Заставки без изменяемого размера за уже открытое окно не считаем.
        /// </summary>
        bool IsStarting(Rule rule, IntPtr self)
        {
            DateTime border = DateTime.UtcNow - StartupPeriod;
            foreach (IntPtr h in WindowInfo.AllCandidates())
            {
                if (h == self || (Native.Style(h) & Native.WS_THICKFRAME) == 0) continue;
                DateTime when;
                lock (gate) if (!seen.TryGetValue(h, out when) || when > border) continue;
                var id = AppIdentity.FromWindow(h);
                if (id != null && rule.Matches(id)) return false;
            }
            return true;
        }

        /// <summary>Переносит уже открытые окна: одного правила или всех (rule = null), кроме окон из skip.</summary>
        public List<IntPtr> PlaceOpen(Rule rule, HashSet<IntPtr> skip = null)
        {
            var moved = new List<IntPtr>();
            foreach (IntPtr h in WindowInfo.AllCandidates())
            {
                if (skip != null && skip.Contains(h)) continue;
                var id = AppIdentity.FromWindow(h);
                if (id == null) continue;
                var r = rule == null ? FindRule(id) : rule.Matches(id) ? rule : null;
                if (r == null) continue;
                var target = Monitors.Find(monitors, r.MonitorId);
                if (target == null) continue;
                int error = Placer.Apply(h, target, r.Mode);
                Report(r, target, error);
                moved.Add(h);
            }
            return moved;
        }

        /// <summary>Кнопка «Открыть»: переносит открытое окно, а если его нет - запускает приложение.</summary>
        public void Open(Rule rule)
        {
            var windows = PlaceOpen(rule);
            if (windows.Count > 0)
            {
                IntPtr h = windows[0];
                if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
                Native.SetForegroundWindow(h);
                return;
            }
            // Окно могло быть спрятано в трей и уже нам знакомо, поэтому переносим его в любом случае.
            lock (gate) forced[rule] = DateTime.UtcNow + StartupPeriod;
            Apps.Start(rule.Launch);
        }

        void Report(Rule r, MonitorInfo m, int error)
        {
            var e = Placed;
            if (e != null) e(r, m, error);
        }
    }
}
