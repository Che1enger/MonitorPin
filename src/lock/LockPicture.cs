using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Timer = System.Windows.Forms.Timer;

[assembly: AssemblyTitle("MonitorPin: обои при блокировке")]
[assembly: AssemblyProduct("MonitorPin")]
[assembly: AssemblyVersion(MonitorPin.HelperInfo.Version)]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

// Пока компьютер заблокирован, показывает обои блокировки или свою картинку на всех мониторах, кроме главного.
// Программа отдельная и маленькая, потому что ей нужно право рисовать поверх экрана блокировки (uiAccess).
namespace MonitorPin
{
    /// <summary>Картинка на весь монитор. Не берёт фокус и ничего не принимает с клавиатуры.</summary>
    internal class Cover : Form
    {
        public Cover(Rectangle bounds, Image picture)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Color.Black;
            BackgroundImageLayout = ImageLayout.Stretch;
            BackgroundImage = picture;
            Bounds = Place = bounds;
        }

        public Rectangle Place { get; private set; }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                const int topmost = 0x8, toolWindow = 0x80, noActivate = 0x08000000;
                var p = base.CreateParams;
                p.ExStyle |= topmost | toolWindow | noActivate;
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        public void Raise()
        {
            const uint noActivate = 0x10;
            Win.SetWindowPos(Handle, new IntPtr(-1), Place.Left, Place.Top, Place.Width, Place.Height, noActivate);
        }
    }

    internal static class Win
    {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int size; public RECT bounds, work; public uint flags; }
        delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);

        /// <summary>Все мониторы, кроме главного. Спрашиваем Windows каждый раз: список в Screen бывает устаревшим.</summary>
        public static List<Rectangle> OtherMonitors()
        {
            var list = new List<Rectangle>();
            MonitorProc proc = delegate(IntPtr m, IntPtr dc, IntPtr rect, IntPtr data)
            {
                var i = new MONITORINFO { size = Marshal.SizeOf(typeof(MONITORINFO)) };
                const uint primary = 1;
                if (GetMonitorInfo(m, ref i) && (i.flags & primary) == 0)
                    list.Add(Rectangle.FromLTRB(i.bounds.Left, i.bounds.Top, i.bounds.Right, i.bounds.Bottom));
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            return list;
        }

        public static bool HasUiAccess()
        {
            const uint query = 8;
            const int tokenUiAccess = 26;
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), query, out token)) return false;
            int value, needed;
            bool ok = GetTokenInformation(token, tokenUiAccess, out value, 4, out needed) && value != 0;
            CloseHandle(token);
            return ok;
        }

        /// <summary>Сколько точек экрана совпало с картинкой: так видно, не закрыла ли её Windows.</summary>
        public static string Compare(Rectangle place, Bitmap picture)
        {
            int same = 0, all = 0;
            IntPtr dc = GetDC(IntPtr.Zero);
            for (int i = 1; i <= 4; i++)
                for (int j = 1; j <= 4; j++)
                {
                    int x = place.Width * i / 5, y = place.Height * j / 5;
                    uint c = GetPixel(dc, place.Left + x, place.Top + y);
                    Color e = picture.GetPixel(x, y);
                    all++;
                    if (c != 0xFFFFFFFF && Math.Abs((int)(c & 255) - e.R) < 16 && Math.Abs((int)(c >> 8 & 255) - e.G) < 16
                        && Math.Abs((int)(c >> 16 & 255) - e.B) < 16) same++;
                }
            ReleaseDC(IntPtr.Zero, dc);
            return same + "/" + all;
        }
    }

    /// <summary>Обои блокировки, подогнанные под размеры мониторов.</summary>
    internal class Pictures
    {
        string key;
        readonly Dictionary<Size, Bitmap> fitted = new Dictionary<Size, Bitmap>();

        public Bitmap Get(Size size)
        {
            Bitmap b;
            return fitted.TryGetValue(size, out b) ? b : null;
        }

        /// <summary>Возвращает old, если ни картинка, ни размеры мониторов не изменились.</summary>
        public static Pictures Load(Pictures old, List<Size> sizes, string custom)
        {
            byte[] data = ReadCustom(custom) ?? ReadLockScreen();
            string key;
            using (var sha = SHA256.Create()) key = Convert.ToBase64String(sha.ComputeHash(data));
            if (old != null && old.key == key && sizes.All(s => old.Get(s) != null)) return old;

            var p = new Pictures { key = key };
            using (var stream = new MemoryStream(data))
            using (var image = Open(stream))
                foreach (var s in sizes.Distinct()) p.fitted[s] = Fit(image, s);
            return p;
        }

        public void Dispose()
        {
            foreach (var b in fitted.Values) b.Dispose();
            fitted.Clear();
        }

        static byte[] ReadCustom(string path)
        {
            try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // Windows сама отдаёт текущие обои блокировки. Вызываем через отражение, чтобы сборке не нужен был Windows SDK.
        static byte[] ReadLockScreen()
        {
            var type = Type.GetType("Windows.System.UserProfile.LockScreen, Windows.System.UserProfile, ContentType=WindowsRuntime", true);
            object source = type.GetMethod("GetImageStream").Invoke(null, null);
            if (source == null) throw new InvalidOperationException("Windows returned no lock screen picture");
            var open = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")
                .GetType("System.IO.WindowsRuntimeStreamExtensions", true)
                .GetMethods().First(m => m.Name == "AsStreamForRead" && m.GetParameters().Length == 1);
            using (var s = (Stream)open.Invoke(null, new[] { source }))
            using (var copy = new MemoryStream())
            {
                s.CopyTo(copy);
                return copy.ToArray();
            }
        }

        static Image Open(Stream s)
        {
            try { return Image.FromStream(s); }
            catch (ArgumentException) { return OpenWithWindowsCodecs(s); }
        }

        // Для форматов, которых нет в System.Drawing, например HEIC или WebP.
        static Image OpenWithWindowsCodecs(Stream s)
        {
            s.Position = 0;
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(s,
                System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var encoder = new System.Windows.Media.Imaging.BmpBitmapEncoder();
            encoder.Frames.Add(decoder.Frames[0]);
            var bmp = new MemoryStream();
            encoder.Save(bmp);
            bmp.Position = 0;
            return Image.FromStream(bmp);
        }

        /// <summary>Заполняет весь монитор без искажений: лишнее по краям обрезается поровну.</summary>
        public static Bitmap Fit(Image image, Size size)
        {
            double k = Math.Max((double)size.Width / image.Width, (double)size.Height / image.Height);
            float w = (float)(size.Width / k), h = (float)(size.Height / k);
            var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(result))
            using (var edges = new ImageAttributes())
            {
                edges.SetWrapMode(WrapMode.TileFlipXY); // иначе по краям появляется тёмная кайма
                g.Clear(Color.Black);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(image, new Rectangle(Point.Empty, size), (image.Width - w) / 2, (image.Height - h) / 2, w, h, GraphicsUnit.Pixel, edges);
            }
            return result;
        }
    }

    internal static class Helper
    {
        static readonly List<Cover> covers = new List<Cover>();
        static readonly Log log = new Log(Log.DefaultFolder);
        static readonly Timer watch = new Timer { Interval = 500 };
        static Pictures pictures;
        static bool locked, loading, again;

        /// <summary>Аргументы: номер процесса MonitorPin и имя события, по которому надо закрыться.</summary>
        [STAThread]
        static int Main(string[] args)
        {
            int parent;
            if (args.Length != 2 || !int.TryParse(args[0], out parent)) return 1;
            if (!Win.HasUiAccess()) return 2;
            using (var single = new Mutex(false, "MonitorPin-LockPicture"))
            {
                bool mine;
                // Прежняя копия может ещё закрываться.
                try { mine = single.WaitOne(5000); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) return 3;
                Run(parent, args[1]);
                single.ReleaseMutex();
            }
            return 0;
        }

        static void Run(int parent, string stopName)
        {
            var ui = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(ui);
            var stop = new Thread(delegate()
            {
                WaitForStop(parent, stopName);
                ui.Post(delegate { Application.Exit(); }, null);
            });
            stop.IsBackground = true;
            stop.Start();

            SessionSwitchEventHandler session = delegate(object s, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) Lock();
                else if (e.Reason == SessionSwitchReason.SessionUnlock) Unlock();
            };
            EventHandler displays = delegate { Refresh(); };
            SystemEvents.SessionSwitch += session;
            SystemEvents.DisplaySettingsChanged += displays;
            watch.Tick += delegate { Watch(); };
            Refresh();

            Application.Run();

            SystemEvents.SessionSwitch -= session;
            SystemEvents.DisplaySettingsChanged -= displays;
            CloseCovers();
        }

        /// <summary>Ждёт, пока MonitorPin закроется или попросит закрыться нас.</summary>
        static void WaitForStop(int parent, string stopName)
        {
            try
            {
                using (var process = Process.GetProcessById(parent))
                using (var ended = new ManualResetEvent(false))
                using (var stop = EventWaitHandle.OpenExisting(stopName))
                {
                    ended.SafeWaitHandle = new SafeWaitHandle(process.Handle, false);
                    WaitHandle.WaitAny(new WaitHandle[] { ended, stop });
                }
            }
            catch (Exception e) { log.Write("lock picture: MonitorPin is gone, " + e.Message); }
        }

        static void Lock()
        {
            locked = true;
            Show();
            Refresh(); // обои могли смениться
            watch.Start();
            var check = new Timer { Interval = 1500 };
            check.Tick += delegate
            {
                check.Dispose();
                if (locked) log.Write("lock: picture on " + covers.Count + " monitor(s), visible points "
                    + string.Join(", ", covers.Select(c => Win.Compare(c.Place, (Bitmap)c.BackgroundImage))));
            };
            check.Start();
        }

        static void Unlock()
        {
            locked = false;
            watch.Stop();
            CloseCovers();
            log.Write("unlock: picture closed");
        }

        /// <summary>Ставит картинки на места. На главный монитор не попадает никогда: там вводят пароль.</summary>
        static void Show()
        {
            var places = Win.OtherMonitors();
            var ready = places.Where(p => pictures != null && pictures.Get(p.Size) != null).ToList();
            if (covers.Select(c => c.Place).SequenceEqual(ready))
            {
                foreach (var c in covers) c.BackgroundImage = pictures.Get(c.Place.Size);
                return;
            }
            CloseCovers();
            foreach (var p in ready)
            {
                var c = new Cover(p, pictures.Get(p.Size));
                covers.Add(c);
                c.Show();
                c.Raise();
                c.Update();
            }
        }

        static void Watch()
        {
            // Монитор могли включить, выключить или сделать главным, пока компьютер заблокирован.
            Show();
            foreach (var c in covers) c.Raise();
        }

        static void CloseCovers()
        {
            foreach (var c in covers) { c.BackgroundImage = null; c.Close(); }
            covers.Clear();
        }

        /// <summary>Перечитывает обои и готовит их под нынешние мониторы, не задерживая окна.</summary>
        static async void Refresh()
        {
            if (loading) { again = true; return; }
            loading = true;
            do
            {
                again = false;
                var sizes = Win.OtherMonitors().Select(r => r.Size).ToList();
                var old = pictures;
                try
                {
                    var fresh = await Task.Run(() => Pictures.Load(old, sizes, HelperInfo.CustomPicture));
                    if (fresh != old)
                    {
                        pictures = fresh;
                        if (locked) Show();
                        if (old != null) old.Dispose();
                    }
                }
                catch (Exception e)
                {
                    log.Write("lock picture: cannot read the picture, " + (e.InnerException ?? e).Message);
                }
                GC.Collect(); // исходная картинка занимает десятки мегабайт, а живём мы долго
            }
            while (again);
            loading = false;
        }
    }
}
