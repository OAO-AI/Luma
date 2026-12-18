using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Luma
{
    /// <summary>One display's captured parameters inside a template.</summary>
    public class TemplateDisplay
    {
        public string Device { get; set; }
        public string Name { get; set; }
        public int Index { get; set; }
        public int Brightness { get; set; }
        public int Contrast { get; set; }
        public bool HasContrast { get; set; }
        public int Warmth { get; set; }
        public bool HasMode { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int RefreshRate { get; set; }
    }

    public class LumaTemplate
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Created { get; set; }
        public string Updated { get; set; }
        public List<TemplateDisplay> Displays { get; set; }
        public bool ScheduleEnabled { get; set; }
        public string Start { get; set; }
        public string End { get; set; }

        public LumaTemplate() { Displays = new List<TemplateDisplay>(); Start = "09:00"; End = "18:00"; }
    }

    /// <summary>Persisted runtime of the periodic template scheduler.</summary>
    public class ScheduleRuntimeFile
    {
        public string ActiveId { get; set; }
        public List<TemplateDisplay> Rollback { get; set; }
        public ScheduleRuntimeFile() { Rollback = new List<TemplateDisplay>(); }
    }

    public class ScheduleRuntimeStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        public string ActiveId = "";
        public List<TemplateDisplay> Rollback = new List<TemplateDisplay>();

        public static string FilePath
        {
            get { return Path.Combine(Settings.DataDir, "schedule_state.json"); }
        }

        public void Load()
        {
            ActiveId = "";
            Rollback = new List<TemplateDisplay>();
            try
            {
                if (!File.Exists(FilePath)) return;
                string text = File.ReadAllText(FilePath, Encoding.UTF8);
                if (string.IsNullOrEmpty(text.Trim())) return;
                ScheduleRuntimeFile f = Json.Deserialize<ScheduleRuntimeFile>(text);
                if (f == null) return;
                ActiveId = f.ActiveId ?? "";
                if (f.Rollback != null) Rollback = f.Rollback;
            }
            catch { ActiveId = ""; Rollback = new List<TemplateDisplay>(); }
        }

        public bool Save(out string error)
        {
            error = null;
            try
            {
                ScheduleRuntimeFile f = new ScheduleRuntimeFile();
                f.ActiveId = ActiveId ?? "";
                f.Rollback = Rollback ?? new List<TemplateDisplay>();
                string json = Json.Serialize(f);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
                return true;
            }
            catch (Exception ex)
            {
                error = "保存定时状态失败：" + ex.Message;
                return false;
            }
        }
    }

    public class TemplateFile
    {
        public List<LumaTemplate> Items { get; set; }
        public TemplateFile() { Items = new List<LumaTemplate>(); }
    }

    /// <summary>
    /// User-defined templates saved in Luma-data\templates.json. Each template
    /// captures every connected display's brightness, contrast, warmth and display mode.
    /// </summary>
    public class TemplateStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        public List<LumaTemplate> Items = new List<LumaTemplate>();

        public static string FilePath
        {
            get { return Path.Combine(Settings.DataDir, "templates.json"); }
        }

        public void Load()
        {
            Items = new List<LumaTemplate>();
            try
            {
                if (!File.Exists(FilePath)) return;
                string text = File.ReadAllText(FilePath, Encoding.UTF8);
                if (string.IsNullOrEmpty(text.Trim())) return;
                TemplateFile f = Json.Deserialize<TemplateFile>(text);
                if (f == null || f.Items == null) return;
                foreach (LumaTemplate t in f.Items)
                {
                    if (t == null || string.IsNullOrEmpty(t.Id)) continue;
                    if (string.IsNullOrEmpty(t.Name)) t.Name = "未命名模板";
                    if (t.Displays == null) t.Displays = new List<TemplateDisplay>();
                    t.Start = NormalizeTime(t.Start, "09:00");
                    t.End = NormalizeTime(t.End, "18:00");
                    Items.Add(t);
                }
            }
            catch { Items = new List<LumaTemplate>(); }
        }

        /// <summary>Returns a strict HH:mm string, falling back to the supplied default.</summary>
        public static string NormalizeTime(string raw, string fallback)
        {
            int minutes;
            string formatted = FormatTime(raw, out minutes);
            return formatted ?? fallback;
        }

        /// <summary>Parses HH:mm (24h). Returns null when invalid.</summary>
        public static string FormatTime(string raw, out int minutes)
        {
            minutes = -1;
            if (raw == null) return null;
            string s = raw.Trim();
            int colon = s.IndexOf(':');
            if (colon != 2 || s.Length != 5) return null;
            int h, m;
            if (!int.TryParse(s.Substring(0, 2), out h)) return null;
            if (!int.TryParse(s.Substring(3, 2), out m)) return null;
            if (h < 0 || h > 23 || m < 0 || m > 59) return null;
            minutes = h * 60 + m;
            return h.ToString("00") + ":" + m.ToString("00");
        }

        public bool Save(out string error)
        {
            error = null;
            try
            {
                TemplateFile f = new TemplateFile();
                f.Items = Items;
                string json = Json.Serialize(f);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
                return true;
            }
            catch (Exception ex)
            {
                error = "保存模板失败：" + ex.Message;
                return false;
            }
        }
    }
}