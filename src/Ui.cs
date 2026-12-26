using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace MonitorPin
{
    /// <summary>Загрузка разметки из ресурсов exe и цвета под тему Windows.</summary>
    internal static class Ui
    {
        public static object Load(string resource)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                return XamlReader.Load(s);
        }

        public static T Find<T>(FrameworkElement root, string name) where T : class
        {
            return (T)root.FindName(name);
        }

        public static bool IsDark { get; private set; }

        public static void ApplyColors(ResourceDictionary r)
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            IsDark = v is int && (int)v == 0;
            Set(r, "Bg", IsDark ? "#1C1D1F" : "#F3F3F3");
            Set(r, "Panel", IsDark ? "#27292C" : "#FFFFFF");
            Set(r, "Popup", IsDark ? "#2E3033" : "#FFFFFF");
            Set(r, "Field", IsDark ? "#36393D" : "#EDEEF0");
            Set(r, "FieldHover", IsDark ? "#44484D" : "#DFE1E5");
            Set(r, "Line", IsDark ? "#474B50" : "#D2D5DA");
            Set(r, "Text", IsDark ? "#F1F2F3" : "#1B1C1E");
            Set(r, "Muted", IsDark ? "#A6ABB2" : "#5A6068");
            Set(r, "Accent", IsDark ? "#60CDFF" : "#005FB8");
            Set(r, "OnAccent", IsDark ? "#00263A" : "#FFFFFF");
            Set(r, "Danger", IsDark ? "#FF99A4" : "#C42B1C");
        }

        static void Set(ResourceDictionary r, string key, string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            r[key] = b;
        }

        /// <summary>Заголовок окна того же цвета, что и само окно.</summary>
        public static void StyleTitleBar(Window w)
        {
            IntPtr h = new WindowInteropHelper(w).EnsureHandle();
            int dark = IsDark ? 1 : 0;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_DARK_MODE, ref dark, 4);
            Color c = ((SolidColorBrush)Application.Current.Resources["Bg"]).Color;
            int bgr = c.R | (c.G << 8) | (c.B << 16);
            Native.DwmSetWindowAttribute(h, Native.DWMWA_CAPTION_COLOR, ref bgr, 4);
        }
    }
}
