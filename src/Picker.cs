using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace MonitorPin
{
    /// <summary>Окно выбора приложений.</summary>
    internal class Picker
    {
        readonly Window window;
        readonly TextBox search;
        readonly ListBox list;
        readonly TextBlock info;
        readonly ComboBox target;
        readonly Button ok;
        readonly ObservableCollection<AppEntry> items = new ObservableCollection<AppEntry>();
        readonly ICollectionView view;
        bool loading = true;
        volatile bool closed;

        public List<AppEntry> Result { get; private set; }
        public MonitorInfo Monitor { get { return (MonitorInfo)target.SelectedItem; } }

        public Picker(Window owner, List<MonitorInfo> monitors)
        {
            window = (Window)Ui.Load("Picker.xaml");
            window.Owner = owner;
            search = Ui.Find<TextBox>(window, "Search");
            list = Ui.Find<ListBox>(window, "List");
            info = Ui.Find<TextBlock>(window, "Info");
            target = Ui.Find<ComboBox>(window, "Target");
            ok = Ui.Find<Button>(window, "Ok");

            // Обычно добавляют то, что должно уйти с главного монитора.
            target.ItemsSource = monitors;
            target.SelectedItem = monitors.FirstOrDefault(m => !m.Primary) ?? monitors.FirstOrDefault();

            view = CollectionViewSource.GetDefaultView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            view.Filter = Filter;
            list.ItemsSource = view;

            search.TextChanged += delegate { view.Refresh(); UpdateInfo(); };
            search.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Down || list.Items.Count == 0) return;
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                list.ScrollIntoView(list.SelectedItem);
                list.UpdateLayout();
                var row = list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem;
                if (row != null) row.Focus();
                e.Handled = true;
            };
            list.SelectionChanged += delegate
            {
                int n = list.SelectedItems.Count;
                ok.IsEnabled = n > 0;
                ok.Content = n > 1 ? "Добавить (" + n + ")" : "Добавить";
            };
            list.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e)
            {
                if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) Accept();
            };
            ok.Click += delegate { Accept(); };
            Ui.Find<Button>(window, "Browse").Click += delegate { Browse(); };
            window.Closed += delegate { closed = true; };
            window.Loaded += delegate { search.Focus(); };
            Ui.StyleTitleBar(window);
            UpdateInfo();
            LoadAsync();
        }

        public bool Show() { return window.ShowDialog() == true; }

        void LoadAsync()
        {
            var t = new Thread(delegate()
            {
                var all = new List<AppEntry>();
                try { all.AddRange(Apps.OpenNow()); } catch (Exception) { }
                Publish(all, false);
                var installed = new List<AppEntry>();
                try { installed = Apps.Installed(); } catch (Exception) { }
                Publish(installed, true);
                foreach (var e in all.Concat(installed))
                {
                    if (closed) return;
                    try { e.Icon = Apps.LoadIcon(e.Launch, e.Exe); } catch (Exception) { }
                }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        void Publish(List<AppEntry> part, bool last)
        {
            window.Dispatcher.BeginInvoke(new Action(delegate
            {
                foreach (var e in part) items.Add(e);
                if (last) loading = false;
                UpdateInfo();
            }));
        }

        bool Filter(object o)
        {
            string q = search.Text.Trim();
            if (q == "") return true;
            var e = (AppEntry)o;
            return Has(e.Name, q) || Has(System.IO.Path.GetFileName(e.Exe), q);
        }

        static bool Has(string s, string q)
        {
            return !string.IsNullOrEmpty(s) && s.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        void UpdateInfo()
        {
            info.Text = !view.IsEmpty ? "" : loading ? "Собираем список приложений…"
                : "Ничего не нашлось. Откройте приложение и вернитесь сюда или укажите его файл.";
        }

        void Browse()
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите приложение или ярлык",
                Filter = "Приложения и ярлыки|*.exe;*.lnk",
                DereferenceLinks = false
            };
            if (d.ShowDialog(window) != true) return;
            var e = Apps.FromFile(d.FileName);
            if (e == null)
            {
                MessageBox.Show(window, "Этот ярлык ведёт не на программу. Откройте приложение и выберите его в разделе «Открыты сейчас».",
                    "MonitorPin", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Result = new List<AppEntry> { e };
            window.DialogResult = true;
        }

        void Accept()
        {
            if (list.SelectedItems.Count == 0) return;
            Result = list.SelectedItems.Cast<AppEntry>().ToList();
            window.DialogResult = true;
        }
    }
}
