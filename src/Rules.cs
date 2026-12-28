using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Xml.Linq;

namespace MonitorPin
{
    /// <summary>Одно правило: приложение, монитор и положение окна.</summary>
    internal class Rule : INotifyPropertyChanged
    {
        public string Name { get; set; }
        public string Exe { get; set; }
        public string Aumid { get; set; }
        public string Launch { get; set; }
        public string MonitorName { get; set; }

        string exeKey;
        public string ExeKey { get { return exeKey ?? (exeKey = AppIdentity.MakeKey(Exe)); } }

        public string Subtitle
        {
            get
            {
                if (!string.IsNullOrEmpty(Exe)) return Exe;
                return (Aumid ?? "").Contains("!") ? "Приложение Microsoft Store" : "Веб-приложение браузера";
            }
        }

        bool enabled = true;
        public bool Enabled
        {
            get { return enabled; }
            set { if (enabled != value) { enabled = value; Raise("Enabled"); } }
        }

        string monitorId;
        public string MonitorId
        {
            get { return monitorId; }
            // null приходит от списка в интерфейсе, пока он перечитывает мониторы.
            set { if (value != null && monitorId != value) { monitorId = value; Raise("MonitorId"); } }
        }

        PlaceMode mode;
        public PlaceMode Mode
        {
            get { return mode; }
            set { if (mode != value) { mode = value; Raise("Mode"); } }
        }

        ImageSource icon;
        public ImageSource Icon
        {
            get { return icon; }
            set { icon = value; Raise("Icon"); }
        }

        public bool Matches(AppIdentity a)
        {
            if (!string.IsNullOrEmpty(Aumid) && string.Equals(Aumid, a.Aumid, StringComparison.OrdinalIgnoreCase)) return true;
            if (a.IsWebApp) return false;
            return ExeKey != "" && ExeKey == a.ExeKey;
        }

        public bool SameApp(AppEntry e)
        {
            if (!string.IsNullOrEmpty(e.Aumid) || !string.IsNullOrEmpty(Aumid))
                return string.Equals(e.Aumid ?? "", Aumid ?? "", StringComparison.OrdinalIgnoreCase);
            return ExeKey == AppIdentity.MakeKey(e.Exe);
        }

        public void Raise(string prop)
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(prop));
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>Хранит правила в XML-файле.</summary>
    internal class RuleStore
    {
        readonly string path;
        public RuleStore(string path) { this.path = path; }

        /// <summary>Показывать экран блокировки на всех мониторах.</summary>
        public bool MirrorOnLock { get; set; }

        public List<Rule> Load()
        {
            if (!File.Exists(path)) return new List<Rule>();
            try
            {
                var root = XDocument.Load(path).Root;
                MirrorOnLock = (string)root.Attribute("mirrorOnLock") == "true";
                return root.Elements("rule").Select(Read).ToList();
            }
            catch (Exception)
            {
                // Повреждённый файл не теряем: откладываем в сторону и начинаем с пустого списка.
                File.Copy(path, path + ".broken", true);
                return new List<Rule>();
            }
        }

        static Rule Read(XElement e)
        {
            PlaceMode mode;
            Enum.TryParse((string)e.Attribute("mode") ?? "", out mode);
            return new Rule
            {
                Name = (string)e.Attribute("name") ?? "",
                Exe = (string)e.Attribute("exe") ?? "",
                Aumid = (string)e.Attribute("aumid") ?? "",
                Launch = (string)e.Attribute("launch") ?? "",
                MonitorId = (string)e.Attribute("monitor") ?? "",
                MonitorName = (string)e.Attribute("monitorName") ?? "",
                Enabled = (string)e.Attribute("enabled") != "false",
                Mode = mode
            };
        }

        public void Save(IEnumerable<Rule> rules)
        {
            var doc = new XDocument(new XElement("monitorpin",
                new XAttribute("mirrorOnLock", MirrorOnLock ? "true" : "false"),
                rules.Select(r => new XElement("rule",
                new XAttribute("name", r.Name ?? ""),
                new XAttribute("exe", r.Exe ?? ""),
                new XAttribute("aumid", r.Aumid ?? ""),
                new XAttribute("launch", r.Launch ?? ""),
                new XAttribute("monitor", r.MonitorId ?? ""),
                new XAttribute("monitorName", r.MonitorName ?? ""),
                new XAttribute("enabled", r.Enabled ? "true" : "false"),
                new XAttribute("mode", r.Mode.ToString())))));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            doc.Save(tmp);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
