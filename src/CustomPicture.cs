using System;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorPin
{
    /// <summary>Своя картинка для экрана блокировки. Храним копию рядом с правилами, поэтому исходный файл можно удалить.</summary>
    internal static class CustomPicture
    {
        /// <summary>Больше не нужно ни одному монитору, а память и место занимает.</summary>
        const int MaxSide = 7680;

        public static bool Exists { get { return File.Exists(HelperInfo.CustomPicture); } }

        public static void Remove() { File.Delete(HelperInfo.CustomPicture); }

        /// <summary>Приводит любой формат, который понимает Windows, к обычному PNG.</summary>
        public static void Convert(string source, string target)
        {
            BitmapSource image;
            int orientation;
            using (var s = File.OpenRead(source))
            {
                const BitmapCreateOptions options = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation;
                var frame = BitmapDecoder.Create(s, options, BitmapCacheOption.None).Frames[0];
                orientation = Orientation(frame);
                double k = Math.Min(1, (double)MaxSide / Math.Max(frame.PixelWidth, frame.PixelHeight));
                image = k < 1 ? new TransformedBitmap(frame, new ScaleTransform(k, k)) : (BitmapSource)frame;
                image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                image = new CachedBitmap(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }

            // Телефоны сохраняют снимок лёжа и пишут рядом, как его повернуть.
            int angle = orientation == 3 || orientation == 4 ? 180 : orientation == 5 || orientation == 6 ? 90 : orientation == 7 || orientation == 8 ? 270 : 0;
            bool mirrored = orientation == 2 || orientation == 4 || orientation == 5 || orientation == 7;
            if (angle != 0) image = new TransformedBitmap(image, new RotateTransform(angle));
            if (mirrored) image = new TransformedBitmap(image, new ScaleTransform(-1, 1));

            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using (var t = File.Create(target)) png.Save(t);
        }

        static int Orientation(BitmapFrame frame)
        {
            try
            {
                var m = frame.Metadata as BitmapMetadata;
                object value = m == null ? null : m.GetQuery("System.Photo.Orientation");
                return value == null ? 1 : System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch (NotSupportedException) { return 1; } // у формата нет таких сведений
        }
    }
}
