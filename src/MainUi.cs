using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MonitorPin
{
    /// <summary>Списки, на которые ссылается разметка главного окна.</summary>
    public class Lists : INotifyPropertyChanged
    {
        object monitors;
        public object Monitors
        {
            get { return monitors; }
            set { monitors = value; if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Monitors")); }
        }
        public object Modes { get { return ModeOption.All; } }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>Главное окно.</summary>
    internal class MainUi
    {
        public Window Window { get; private set; }
        public event Action HiddenToTray;
        public bool Exiting;

        readonly RuleStore store;
        readonly Watcher watcher;
        readonly LockPicture picture;
        readonly ObservableCollection<Rule> rules;
        readonly Lists lists = new Lists();
        readonly Canvas map;
        readonly TextBlock status;
        readonly FrameworkElement empty;
        readonly CheckBox autostart, lockPicture;
        readonly Button choosePicture, resetPicture;
        List<MonitorInfo> monitors = new List<MonitorInfo>();
        bool refreshing, switching;

        public MainUi(RuleStore store, Watcher watcher, LockPicture picture)
        {
            this.store = store;
            this.watcher = watcher;
            this.picture = picture;
            rules = new ObservableCollection<Rule>(store.Load());
            foreach (var r in rules) r.PropertyChanged += RuleChanged;

            Window = (Window)Ui.Load("Main.xaml");
            Window.Tag = lists;
            Window.Icon = Program.LoadIcon();
            map = Ui.Find<Canvas>(Window, "Map");
            status = Ui.Find<TextBlock>(Window, "Status");
            empty = Ui.Find<FrameworkElement>(Window, "Empty");
            autostart = Ui.Find<CheckBox>(Window, "Autostart");

            var list = Ui.Find<ItemsControl>(Window, "Rules");
            RefreshMonitors();
            list.ItemsSource = rules;
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowClick));
            Ui.Find<Button>(Window, "Add").Click += delegate { AddApps(); };
            Ui.Find<Button>(Window, "Arrange").Click += delegate { Arrange(); };
            map.SizeChanged += delegate { DrawMap(); };

            autostart.IsChecked = Autostart.Enabled;
            autostart.Checked += delegate { SetAutostart(true); };
            autostart.Unchecked += delegate { SetAutostart(false); };

            lockPicture = Ui.Find<CheckBox>(Window, "LockPicture");
            lockPicture.IsChecked = store.LockPicture;
            // Не Click: его не бывает, когда переключатель нажимают через экранный диктор.
            lockPicture.Checked += delegate { SwitchLockPicture(true); };
            lockPicture.Unchecked += delegate { SwitchLockPicture(false); };
            choosePicture = Ui.Find<Button>(Window, "ChoosePicture");
            resetPicture = Ui.Find<Button>(Window, "ResetPicture");
            choosePicture.Click += delegate { ChoosePicture(); };
            resetPicture.Click += delegate { SetPicture(null); };
            ShowPictureButtons();

            Window.Closing += delegate(object s, CancelEventArgs e)
            {
                if (Exiting) return;
                e.Cancel = true;
                Window.Hide();
                if (HiddenToTray != null) HiddenToTray();
            };
            watcher.Placed += (r, m, err) => Window.Dispatcher.BeginInvoke(new Action(() => ShowPlaced(r, m, err)));
            status.Text = "При закрытии окна программа остаётся в трее";
            if (store.LockPicture) StartLockPicture();
            Ui.StyleTitleBar(Window);
            RulesChanged(false);
            LoadIcons(rules.ToList());
        }

        public void Show()
        {
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            Window.Show();
            Window.Activate();
        }

        // ---- Мониторы ----

        public void RefreshMonitors()
        {
            refreshing = true;
            monitors = Monitors.GetAll();
            foreach (var r in rules)
            {
                var m = Monitors.Find(monitors, r.MonitorId);
                if (m == null) continue;
                r.MonitorId = m.Id; // монитор переткнули в другой порт - запоминаем новый адрес
                r.MonitorName = m.Name;
            }
            // Отключённые мониторы остаются в списке, чтобы правило не потерялось.
            var shown = new List<MonitorInfo>(monitors);
            foreach (var r in rules)
                if (!string.IsNullOrEmpty(r.MonitorId) && shown.All(m => m.Id != r.MonitorId))
                    shown.Add(new MonitorInfo { Id = r.MonitorId, Name = string.IsNullOrEmpty(r.MonitorName) ? "Монитор" : r.MonitorName, Connected = false });
            lists.Monitors = shown;
            foreach (var r in rules) r.Raise("MonitorId");
            refreshing = false;

            watcher.SetMonitors(monitors);
            DrawMap();
        }

        void DrawMap()
        {
            map.Children.Clear();
            if (monitors.Count == 0 || map.ActualWidth < 10) return;
            int left = monitors.Min(m => m.Bounds.Left), top = monitors.Min(m => m.Bounds.Top);
            int right = monitors.Max(m => m.Bounds.Right), bottom = monitors.Max(m => m.Bounds.Bottom);
            double k = Math.Min(map.ActualWidth / (right - left), map.ActualHeight / (bottom - top));
            double ox = (map.ActualWidth - (right - left) * k) / 2, oy = (map.ActualHeight - (bottom - top) * k) / 2;

            foreach (var m in monitors)
            {
                var tile = Tile(m, m.Bounds.Width * k - 6, m.Bounds.Height * k - 6);
                Canvas.SetLeft(tile, ox + (m.Bounds.Left - left) * k + 3);
                Canvas.SetTop(tile, oy + (m.Bounds.Top - top) * k + 3);
                map.Children.Add(tile);
            }
        }

        FrameworkElement Tile(MonitorInfo m, double w, double h)
        {
            var text = new StackPanel();
            text.Children.Add(Label(m.Number + " · " + m.Name, "Text", 13, FontWeights.SemiBold));
            text.Children.Add(Label(m.Resolution + (m.Primary ? ", главный" : ""), "Muted", 12, FontWeights.Normal));

            var icons = new WrapPanel { VerticalAlignment = VerticalAlignment.Bottom };
            foreach (var r in rules.Where(r => r.Enabled && r.MonitorId == m.Id))
            {
                var img = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 6, 6, 0), ToolTip = r.Name };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                img.SetBinding(Image.SourceProperty, new Binding("Icon") { Source = r });
                icons.Children.Add(img);
            }

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.Children.Add(text);
            Grid.SetRow(icons, 1);
            grid.Children.Add(icons);

            var b = new Border
            {
                Width = Math.Max(20, w), Height = Math.Max(20, h), Child = grid, Padding = new Thickness(10, 8, 8, 9),
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ClipToBounds = true,
                ToolTip = "Нажмите, чтобы увидеть, какой это монитор"
            };
            b.SetResourceReference(Border.BackgroundProperty, "Field");
            b.SetResourceReference(Border.BorderBrushProperty, "Line");
            b.MouseEnter += delegate { b.SetResourceReference(Border.BorderBrushProperty, "Accent"); };
            b.MouseLeave += delegate { b.SetResourceReference(Border.BorderBrushProperty, "Line"); };
            b.MouseLeftButtonUp += delegate { Identify(m); };
            return b;
        }

        static TextBlock Label(string s, string brush, double size, FontWeight weight)
        {
            var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        /// <summary>Крупно показывает номер на самом мониторе.</summary>
        void Identify(MonitorInfo m)
        {
            var num = Label(m.Number.ToString(), "Text", 120, FontWeights.SemiBold);
            num.HorizontalAlignment = HorizontalAlignment.Center;
            var name = Label(m.Name, "Muted", 20, FontWeights.Normal);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(num);
            panel.Children.Add(name);
            var box = new Border { Child = panel, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2) };
            box.SetResourceReference(Border.BackgroundProperty, "Panel");
            box.SetResourceReference(Border.BorderBrushProperty, "Accent");
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Width = 340, Height = 260, Content = box, FontFamily = Window.FontFamily,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = Window.Left, Top = Window.Top
            };
            IntPtr h = new WindowInteropHelper(w).EnsureHandle();
            Native.RECT r;
            for (int i = 0; i < 2; i++) // второй раз - если у монитора другой масштаб
            {
                Native.GetWindowRect(h, out r);
                var d = Placer.Center(r, m.Bounds, false);
                Native.SetWindowPos(h, IntPtr.Zero, d.Left, d.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            }
            w.Show();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            timer.Tick += delegate { timer.Stop(); w.Close(); };
            timer.Start();
        }

        // ---- Правила ----

        void AddApps()
        {
            var p = new Picker(Window, monitors);
            if (!p.Show() || p.Monitor == null) return;
            var added = new List<Rule>();
            foreach (var e in p.Result)
            {
                var existing = rules.FirstOrDefault(r => r.SameApp(e));
                if (existing != null)
                {
                    // Уже в списке: просто меняем монитор, второго правила не заводим.
                    existing.MonitorId = p.Monitor.Id;
                    existing.Enabled = true;
                    continue;
                }
                var rule = new Rule
                {
                    Name = e.Name, Exe = e.Exe, Aumid = e.Aumid, Launch = e.Launch, Icon = e.Icon,
                    MonitorId = p.Monitor.Id, MonitorName = p.Monitor.Name
                };
                rule.PropertyChanged += RuleChanged;
                rules.Add(rule);
                added.Add(rule);
            }
            RulesChanged(true);
            LoadIcons(added);
            if (added.Count > 0)
                Ui.Find<ScrollViewer>(Window, "Scroll").ScrollToEnd();
        }

        void RowClick(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button;
            var rule = b == null ? null : b.DataContext as Rule;
            if (rule == null) return;
            if ((string)b.Tag == "delete")
            {
                rule.PropertyChanged -= RuleChanged;
                rules.Remove(rule);
                RulesChanged(true);
                status.Text = rule.Name + ": убрано из списка";
            }
            else if ((string)b.Tag == "open")
            {
                Task.Run(delegate
                {
                    try { watcher.Open(rule); }
                    catch (Exception ex)
                    {
                        Window.Dispatcher.BeginInvoke(new Action(() => status.Text = "Не удалось запустить " + rule.Name + ": " + ex.Message));
                    }
                });
            }
        }

        public void Arrange()
        {
            Task.Run(delegate
            {
                int n = watcher.PlaceOpen(null).Count;
                Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (n == 0) status.Text = "Ни одно приложение из списка сейчас не открыто";
                }));
            });
        }

        void RuleChanged(object sender, PropertyChangedEventArgs e)
        {
            if (refreshing || e.PropertyName == "Icon") return;
            var r = (Rule)sender;
            var m = monitors.FirstOrDefault(x => x.Id == r.MonitorId);
            if (m != null) r.MonitorName = m.Name;
            RulesChanged(true);
        }

        void RulesChanged(bool save)
        {
            watcher.SetRules(rules);
            empty.Visibility = rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DrawMap();
            if (save) SaveRules();
        }

        void SaveRules()
        {
            try { store.Save(rules); }
            catch (Exception ex) { status.Text = "Не удалось сохранить настройки: " + ex.Message; }
        }

        // ---- Обои при блокировке ----

        async void StartLockPicture()
        {
            string error = await Task.Run(() => picture.Start());
            if (error != null) status.Text = "Обои при блокировке не работают: " + error;
        }

        async void SwitchLockPicture(bool on)
        {
            if (switching) return;
            SetSwitching(true);
            string error = await Task.Run(() => on ? picture.TurnOn() : picture.TurnOff());

            // Выключается в любом случае: программа с обоями уже закрыта, даже если удалить её не разрешили.
            store.LockPicture = on && error == null;
            lockPicture.IsChecked = store.LockPicture;
            if (on) status.Text = error == null ? "При блокировке на втором мониторе будут обои" : "Не удалось включить обои: " + error;
            else status.Text = error == null ? "Обои при блокировке выключены" : "Обои выключены, но программа осталась в Program Files: " + error;
            SetSwitching(false);
            SaveRules();
        }

        void ChoosePicture()
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите картинку для второго монитора",
                Filter = "Картинки|*.png;*.jpg;*.jpeg;*.jfif;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.heif;*.avif;*.jxl|Все файлы|*.*"
            };
            if (d.ShowDialog(Window) == true) SetPicture(d.FileName);
        }

        async void SetPicture(string file)
        {
            if (switching) return;
            SetSwitching(true);
            string error = await Task.Run(() => picture.SetPicture(file));
            if (error != null) status.Text = "Картинка не изменилась: " + error;
            else status.Text = file == null ? "При блокировке снова будут обои" : "При блокировке будет ваша картинка";
            SetSwitching(false);
        }

        void SetSwitching(bool on)
        {
            switching = on;
            if (on) status.Text = "Подождите. Если Windows спросит разрешение, подтвердите";
            lockPicture.IsEnabled = choosePicture.IsEnabled = resetPicture.IsEnabled = !on;
            ShowPictureButtons();
        }

        void ShowPictureButtons()
        {
            bool custom = CustomPicture.Exists;
            choosePicture.Content = custom ? "Другая картинка" : "Своя картинка";
            choosePicture.Visibility = store.LockPicture ? Visibility.Visible : Visibility.Collapsed;
            resetPicture.Visibility = store.LockPicture && custom ? Visibility.Visible : Visibility.Collapsed;
        }

        void ShowPlaced(Rule r, MonitorInfo m, int error)
        {
            if (error == 0)
                status.Text = DateTime.Now.ToString("HH:mm") + "  " + r.Name + " → монитор " + m.Number;
            else if (error == Placer.AccessDenied)
                status.Text = r.Name + " работает от имени администратора. Чтобы двигать его окно, запустите MonitorPin так же";
            else
                status.Text = "Не удалось перенести " + r.Name + " (ошибка Windows " + error + ")";
        }

        static void LoadIcons(List<Rule> list)
        {
            var need = list.Where(r => r.Icon == null).ToList();
            if (need.Count == 0) return;
            var t = new Thread(delegate()
            {
                foreach (var r in need)
                    try { r.Icon = Apps.LoadIcon(r.Launch, r.Exe); } catch (Exception) { }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        void SetAutostart(bool on)
        {
            if (Autostart.Enabled == on) return;
            try { Autostart.Enabled = on; }
            catch (Exception ex) { status.Text = "Не удалось изменить автозапуск: " + ex.Message; }
            autostart.IsChecked = Autostart.Enabled;
        }
    }
}
