using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("MonitorPin")]
[assembly: AssemblyProduct("MonitorPin")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace MonitorPin
{
    internal static class Autostart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "MonitorPin";
        static string Command { get { return "\"" + Program.ExePath + "\" --tray"; } }

        public static bool Enabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Key))
                    return k != null && k.GetValue(Name) != null;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (value) k.SetValue(Name, Command);
                    else k.DeleteValue(Name, false);
                }
            }
        }

        /// <summary>Если exe переложили в другую папку, поправляет путь в автозапуске.</summary>
        public static void FixPath()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key, true))
            {
                var old = k == null ? null : k.GetValue(Name) as string;
                if (old != null && !string.Equals(old, Command, StringComparison.OrdinalIgnoreCase)) k.SetValue(Name, Command);
            }
        }
    }

    internal static class Program
    {
        public static readonly string ExePath = Assembly.GetExecutingAssembly().Location;

        [STAThread]
        static void Main(string[] args)
        {
            bool tray = args.Contains("--tray");
            int c = Array.IndexOf(args, "--config");
            bool custom = c >= 0 && c + 1 < args.Length;
            string config = custom ? Path.GetFullPath(args[c + 1])
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorPin", "rules.xml");

            // Вторая копия не нужна: просим уже работающую показать окно.
            string id = "MonitorPin-" + (custom ? config.ToLowerInvariant().GetHashCode().ToString("x") : "main");
            bool first;
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, id, out first))
            {
                if (!first) { signal.Set(); return; }
                Run(config, tray, custom, signal);
            }
        }

        static void Run(string config, bool tray, bool custom, EventWaitHandle signal)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Ui.ApplyColors(app.Resources);
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Ui.Load("Theme.xaml"));
            if (!custom) try { Autostart.FixPath(); } catch (Exception) { }

            var watcher = new Watcher();
            string folder = Path.GetDirectoryName(config);
            Directory.CreateDirectory(folder);
            var log = new Log(Path.Combine(folder, "log.txt"));
            var mirror = new LockMirror(watcher, log, folder);
            var ui = new MainUi(new RuleStore(config), watcher, mirror);

            var icon = new Forms.NotifyIcon { Text = "MonitorPin", Icon = System.Drawing.Icon.ExtractAssociatedIcon(ExePath) };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Открыть MonitorPin", null, delegate { ui.Show(); });
            menu.Items.Add("Расставить открытые окна", null, delegate { ui.Arrange(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { ui.Exiting = true; app.Shutdown(); });
            icon.ContextMenuStrip = menu;
            icon.MouseClick += delegate(object s, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) ui.Show(); };
            icon.Visible = true;

            bool told = false;
            ui.HiddenToTray += delegate
            {
                if (told) return;
                told = true;
                icon.ShowBalloonTip(4000, "MonitorPin продолжает работать",
                    "Окна открываются на своих мониторах. Чтобы закрыть программу, нажмите правой кнопкой на значок в трее.", Forms.ToolTipIcon.None);
            };

            EventHandler displays = delegate { app.Dispatcher.BeginInvoke(new Action(ui.RefreshMonitors)); };
            SystemEvents.DisplaySettingsChanged += displays;
            UserPreferenceChangedEventHandler prefs = delegate(object s, UserPreferenceChangedEventArgs e)
            {
                if (e.Category != UserPreferenceCategory.General) return;
                app.Dispatcher.BeginInvoke(new Action(delegate { Ui.ApplyColors(app.Resources); Ui.StyleTitleBar(ui.Window); }));
            };
            SystemEvents.UserPreferenceChanged += prefs;
            var wait = ThreadPool.RegisterWaitForSingleObject(signal,
                delegate { app.Dispatcher.BeginInvoke(new Action(ui.Show)); }, null, -1, false);

            SessionSwitchEventHandler session = delegate(object s, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) mirror.Lock();
                else if (e.Reason == SessionSwitchReason.SessionUnlock) mirror.Unlock();
            };
            SystemEvents.SessionSwitch += session;
            SessionEndingEventHandler ending = delegate { mirror.RestoreNow(); };
            SystemEvents.SessionEnding += ending;
            mirror.Recover();

            // При входе в Windows часть программ успевает открыться раньше нас - расставляем и их.
            watcher.Start(tray);
            if (!tray) ui.Show();
            app.Run();

            wait.Unregister(null);
            SystemEvents.DisplaySettingsChanged -= displays;
            SystemEvents.UserPreferenceChanged -= prefs;
            SystemEvents.SessionSwitch -= session;
            SystemEvents.SessionEnding -= ending;
            mirror.RestoreNow();
            watcher.Stop();
            icon.Visible = false;
            icon.Dispose();
        }

        public static ImageSource LoadIcon()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                return BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
    }
}
