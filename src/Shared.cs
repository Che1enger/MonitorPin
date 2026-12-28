using System;
using System.IO;

namespace MonitorPin
{
    /// <summary>Общее для MonitorPin и программы с обоями: файл входит в обе сборки.</summary>
    internal static class HelperInfo
    {
        /// <summary>Поднимайте при каждом изменении src/lock, иначе у пользователей останется старая копия.</summary>
        public const string Version = "1.1.0.0";

        /// <summary>Своя картинка вместо обоев блокировки. Файла нет - показываем обои.</summary>
        public static readonly string CustomPicture = Path.Combine(Log.DefaultFolder, "picture.png");
    }

    /// <summary>Короткий журнал рядом с правилами: по нему видно, что было, пока компьютер заблокирован.</summary>
    internal class Log
    {
        public static readonly string DefaultFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorPin");

        readonly string path;
        public Log(string folder) { path = Path.Combine(folder, "log.txt"); }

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
