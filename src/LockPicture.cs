using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace MonitorPin
{
    /// <summary>
    /// Обои блокировки на остальных мониторах. Windows оставляет их чёрными и не пускает поверх обычные окна,
    /// поэтому картинку показывает отдельная программа LockPicture.exe с правом uiAccess. Такое право Windows даёт
    /// только подписанной программе из Program Files: её установка один раз требует администратора.
    /// </summary>
    internal class LockPicture
    {
        public const string Argument = "--lock-picture";
        static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MonitorPin");
        static readonly string exe = Path.Combine(folder, "LockPicture.exe");

        readonly object gate = new object();
        readonly Log log;
        Process helper;
        EventWaitHandle stop;
        bool wanted;

        public LockPicture(Log log) { this.log = log; }

        // ---- Обычная часть. Методы возвращают null или текст ошибки для пользователя ----

        public string TurnOn()
        {
            if (InstalledVersion() == HelperInfo.Version && Start() == null) return null;
            Stop(); // старую копию нельзя заменить, пока она работает
            string error = Elevate("install") ?? Start();
            if (error != null) Stop();
            return error;
        }

        public string TurnOff()
        {
            Stop();
            return File.Exists(exe) ? Elevate("remove") : null;
        }

        /// <summary>Меняет картинку на свою. source = null возвращает обои блокировки.</summary>
        public string SetPicture(string source)
        {
            string ready = HelperInfo.CustomPicture + ".tmp";
            try
            {
                if (source != null) CustomPicture.Convert(source, ready);
                if (InstalledVersion() != HelperInfo.Version)
                {
                    // Прежняя версия программы о своей картинке не знает, её надо обновить.
                    string error = TurnOn();
                    if (error != null) { Start(); return error; }
                }
                CustomPicture.Remove();
                if (source != null) File.Move(ready, HelperInfo.CustomPicture);
            }
            catch (NotSupportedException) { return Failed("это не картинка, или Windows не знает такой формат"); }
            catch (FileFormatException) { return Failed("файл повреждён"); }
            catch (Exception e) { return Failed(e.Message); } // у кодеков бывают и свои ошибки
            finally { File.Delete(ready); }
            Stop();
            return Start(); // новая картинка готовится сразу, а не при блокировке
        }

        public string Start()
        {
            lock (gate)
            {
                wanted = true;
                if (Running()) return null;
                if (!File.Exists(exe)) return Failed("программа LockPicture.exe не установлена");
                if (stop != null) stop.Dispose();
                string name = "MonitorPin-stop-" + Guid.NewGuid().ToString("N");
                stop = new EventWaitHandle(false, EventResetMode.ManualReset, name);
                try
                {
                    // Программы с uiAccess запускаются только через оболочку.
                    helper = Process.Start(new ProcessStartInfo(exe, Process.GetCurrentProcess().Id + " " + name) { UseShellExecute = true });
                    if (helper != null && helper.WaitForExit(700)) return Failed("LockPicture.exe закрылась, код " + helper.ExitCode);
                }
                catch (Win32Exception e) { return Failed(e.Message); }
                return null;
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                wanted = false;
                if (stop != null) stop.Set();
                try { if (helper != null) helper.WaitForExit(3000); }
                catch (Win32Exception) { }
                helper = null;
            }
        }

        /// <summary>Поднимает программу, если она почему-то закрылась.</summary>
        public void Check()
        {
            if (wanted && !Running()) Start();
        }

        bool Running()
        {
            try { return helper != null && !helper.HasExited; }
            catch (Win32Exception) { return false; }
        }

        string Failed(string reason)
        {
            log.Write("lock picture: " + reason);
            return reason;
        }

        static string InstalledVersion()
        {
            return File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).FileVersion : null;
        }

        /// <summary>Запускает ещё одну копию MonitorPin от имени администратора: она ставит или убирает программу и выходит.</summary>
        string Elevate(string command)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Program.ExePath, Argument + " " + command) { UseShellExecute = true, Verb = "runas" }))
                {
                    p.WaitForExit();
                    return p.ExitCode == 0 ? null : Failed(command == "install"
                        ? "установка не удалась (код " + p.ExitCode + ")" : "удаление не удалось (код " + p.ExitCode + ")");
                }
            }
            catch (Win32Exception e)
            {
                const int cancelled = 1223;
                return Failed(e.NativeErrorCode == cancelled ? "нет разрешения администратора" : e.Message);
            }
        }

        // ---- Часть с правами администратора ----

        /// <summary>Возвращает код выхода: 0 - получилось.</summary>
        public static int RunElevated(string command)
        {
            using (var user = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
            try
            {
                if (command == "install") return Install();
                if (command == "remove") return Remove();
                return 3;
            }
            catch (IOException) { return 4; }
            catch (UnauthorizedAccessException) { return 5; }
        }

        static int Install()
        {
            CloseRunning();
            Directory.CreateDirectory(folder);
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("LockPicture.exe"))
            using (var target = File.Create(exe)) source.CopyTo(target);
            if (PowerShell(Sign.Replace("{exe}", exe.Replace("'", "''")))) return 0;
            DeleteFiles();
            return 6;
        }

        static int Remove()
        {
            CloseRunning();
            DeleteFiles();
            return PowerShell(RemoveCertificates + "Remove-Certificates ''") ? 0 : 7;
        }

        static void CloseRunning()
        {
            foreach (var p in Process.GetProcessesByName("LockPicture"))
                using (p)
                    try
                    {
                        if (!string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) continue;
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { } // уже закрылась
        }

        static void DeleteFiles()
        {
            if (File.Exists(exe)) File.Delete(exe);
            // В этой папке может лежать и сам MonitorPin.exe, поэтому удаляем только пустую.
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }

        const string RemoveCertificates = @"
$ErrorActionPreference = 'Stop'
$name = 'CN=MonitorPin lock picture (this PC only)'
function Remove-Certificates($except) {
    foreach ($store in 'My', 'Root') {
        foreach ($c in @(Get-ChildItem ""Cert:\LocalMachine\$store"" | Where-Object { $_.Subject -eq $name -and $_.Thumbprint -ne $except })) {
            if ($store -eq 'My') { Remove-Item $c.PSPath -DeleteKey } else { Remove-Item $c.PSPath }
        }
    }
}
";

        // Сертификат создаётся на этом компьютере и только для этой программы. Его ключ удаляется сразу после подписи,
        // поэтому подписать им что-нибудь ещё уже никто не сможет.
        const string Sign = RemoveCertificates + @"
try {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $name -CertStoreLocation Cert:\LocalMachine\My -KeyExportPolicy NonExportable -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(10)
    $root = New-Object Security.Cryptography.X509Certificates.X509Store 'Root', 'LocalMachine'
    $root.Open('ReadWrite')
    $root.Add((New-Object Security.Cryptography.X509Certificates.X509Certificate2 (, $cert.RawData)))
    $root.Close()
    [void](Set-AuthenticodeSignature '{exe}' -Certificate $cert -HashAlgorithm SHA256)
    Remove-Item ""Cert:\LocalMachine\My\$($cert.Thumbprint)"" -DeleteKey
    Remove-Certificates $cert.Thumbprint
    if ((Get-AuthenticodeSignature '{exe}').Status -ne 'Valid') { throw 'signature' }
} catch {
    Remove-Certificates ''
    exit 1
}
";

        static bool PowerShell(string script)
        {
            string home = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0");
            var start = new ProcessStartInfo(Path.Combine(home, "powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = home
            };
            // Только модули самой Windows: путь из окружения пользователя мог бы подсунуть чужие.
            start.EnvironmentVariables["PSModulePath"] = Path.Combine(home, "Modules");
            using (var p = Process.Start(start))
            {
                p.WaitForExit();
                return p.ExitCode == 0;
            }
        }
    }
}
