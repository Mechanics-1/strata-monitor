using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyProduct("Strata Monitor")]
[assembly: System.Reflection.AssemblyTitle("Strata Monitor")]

namespace StrataMonitor
{
    // ---------------- JSON DTOs ----------------

    [DataContract]
    public class DtoSlot
    {
        [DataMember(Name = "slot")] public double slot;
        [DataMember(Name = "state")] public string state;
        [DataMember(Name = "held_tokens")] public double? held_tokens;
    }

    [DataContract]
    public class DtoLive
    {
        [DataMember(Name = "state")] public string state;
        [DataMember(Name = "phase")] public string phase;
        [DataMember(Name = "queued")] public double? queued;
        [DataMember(Name = "running")] public double? running;
        [DataMember(Name = "parallel")] public double? parallel;
        [DataMember(Name = "waiting")] public double? waiting;
        [DataMember(Name = "admitting")] public double? admitting;
        [DataMember(Name = "prompt_tokens")] public double? prompt_tokens;
        [DataMember(Name = "prompt_read")] public double? prompt_read;
        [DataMember(Name = "prompt_total")] public double? prompt_total;
        [DataMember(Name = "generated")] public double? generated;
        [DataMember(Name = "max_tokens")] public double? max_tokens;
        [DataMember(Name = "tok_s")] public double? tok_s;
        [DataMember(Name = "tok_s_mean")] public double? tok_s_mean;
        [DataMember(Name = "prefill_tok_s_mean")] public double? prefill_tok_s_mean;
        [DataMember(Name = "reused")] public double? reused;
        [DataMember(Name = "slots")] public List<DtoSlot> slots;
    }

    [DataContract]
    public class DtoEngine
    {
        [DataMember(Name = "model")] public string model;
        [DataMember(Name = "max_context")] public double? max_context;
        [DataMember(Name = "version")] public string version;
    }

    [DataContract]
    public class DtoHardware
    {
        [DataMember(Name = "gpu_util")] public double? gpu_util;
        [DataMember(Name = "gpu_mem_used")] public double? gpu_mem_used;
        [DataMember(Name = "gpu_mem_total")] public double? gpu_mem_total;
        [DataMember(Name = "gpu_temp")] public double? gpu_temp;
        [DataMember(Name = "gpu_power")] public double? gpu_power;
        [DataMember(Name = "cpu")] public double? cpu;
    }

    [DataContract]
    public class DtoConvCache
    {
        [DataMember(Name = "slots")] public double? slots;
        [DataMember(Name = "parked")] public double? parked;
    }

    [DataContract]
    public class DtoMetrics
    {
        [DataMember(Name = "engine")] public DtoEngine engine;
        [DataMember(Name = "live")] public DtoLive live;
        [DataMember(Name = "hardware")] public DtoHardware hardware;
        [DataMember(Name = "conversation_cache")] public DtoConvCache conversation_cache;
    }

    [DataContract]
    public class DtoHealth
    {
        [DataMember(Name = "status")] public string status;
        [DataMember(Name = "model")] public string model;
        [DataMember(Name = "max_context")] public double? max_context;
        [DataMember(Name = "loaded")] public bool? loaded;
    }

    [DataContract]
    public class DtoSettings
    {
        [DataMember(Name = "url")] public string url;
        [DataMember(Name = "api_key")] public string api_key;
        [DataMember(Name = "poll_interval_sec")] public double? poll_interval_sec;
        [DataMember(Name = "notify")] public bool? notify;
    }

    // ---------------- runtime state ----------------

    public class Snapshot
    {
        public bool Online;
        public bool HasMetrics;
        public bool AuthError;
        public bool Unloaded;
        public string LiveState = "";
        public string Phase = "";
        public double TokS, TokSMean, PrefillTokS;
        public double CtxTokens, MaxContext, Reused;
        public double Generated, MaxTokens;
        public double PromptRead = -1, PromptTotal = -1;
        public double Running, Parallel, Queued, Waiting;
        public List<DtoSlot> Slots;
        public double Parked, CacheSlots;
        public double GpuUtil = -1, GpuMemUsed = -1, GpuMemTotal = -1, GpuTemp = -1, GpuPower = -1, Cpu = -1;
        public string Model = "";
        public string Version = "";
        public string Error = "";
    }

    public class AppSettings
    {
        public string Url = "http://127.0.0.1:8080";
        public string ApiKey = "";
        public double PollIntervalSec = 2;
        public bool Notify = true;

        public static string Dir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "StrataMonitor");
            }
        }

        public static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }
        public static string LogPath { get { return Path.Combine(Dir, "monitor.log"); } }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(FilePath)) { s.Save(); return s; }
                var d = Util.FromJson<DtoSettings>(File.ReadAllText(FilePath, Encoding.UTF8));
                if (d == null) return s;
                if (!string.IsNullOrEmpty(d.url)) s.Url = d.url.TrimEnd('/');
                if (d.api_key != null) s.ApiKey = d.api_key;
                if (d.poll_interval_sec.HasValue && d.poll_interval_sec.Value >= 1 && d.poll_interval_sec.Value <= 30)
                    s.PollIntervalSec = d.poll_interval_sec.Value;
                if (d.notify.HasValue) s.Notify = d.notify.Value;
            }
            catch (Exception ex) { Util.Log("settings load: " + ex.Message); }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var ci = CultureInfo.InvariantCulture;
                var sb = new StringBuilder();
                sb.Append("{\n");
                sb.Append("  \"url\": \"" + Util.Esc(Url) + "\",\n");
                sb.Append("  \"api_key\": \"" + Util.Esc(ApiKey) + "\",\n");
                sb.Append("  \"poll_interval_sec\": " + PollIntervalSec.ToString("0.#", ci) + ",\n");
                sb.Append("  \"notify\": " + (Notify ? "true" : "false") + "\n");
                sb.Append("}\n");
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) { Util.Log("settings save: " + ex.Message); }
        }
    }

    // ---------------- helpers ----------------

    public static class Util
    {
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);

        public static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

        public static T FromJson<T>(string json) where T : class
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return new DataContractJsonSerializer(typeof(T)).ReadObject(ms) as T;
        }

        public static string Esc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
        }

        public static string K(double v)
        {
            if (v >= 1000000) return (v / 1000000).ToString("0.##", Ci) + "M";
            if (v >= 10000) return Math.Round(v / 1000).ToString("0", Ci) + "k";
            if (v >= 1000) return (v / 1000).ToString("0.#", Ci) + "k";
            return v.ToString("0", Ci);
        }

        public static string Gb(double bytes) { return (bytes / 1073741824.0).ToString("0.#", Ci); }

        public static double ClampPct(double a, double b)
        {
            if (b <= 0) return 0;
            double p = 100.0 * a / b;
            if (p < 0) p = 0; if (p > 100) p = 100;
            return p;
        }

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                var fi = new FileInfo(AppSettings.LogPath);
                if (fi.Exists && fi.Length > 120000) fi.Delete();
                File.AppendAllText(AppSettings.LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\n", Encoding.UTF8);
            }
            catch { }
        }
    }

    public class HttpResult
    {
        public bool Ok;
        public int Status;
        public string Body = "";
        public string Err = "";
    }

    // ---------------- main window (hidden) ----------------

    public class MainForm : Form
    {
        private readonly AppSettings _cfg;
        private NotifyIcon _tray;
        private ContextMenuStrip _menu;
        private Thread _worker;
        private volatile bool _stop;
        private Icon _curIcon;
        private string _iconKey = "";
        private bool _prevOnline = true;
        private bool _prevLoaded = true;
        private ToolStripMenuItem miStatus, miErr, miSpeed, miCtx, miGen, miReused;
        private ToolStripMenuItem miSlots, miQueue, miConv, miGpu, miCpu, miModel;
        private readonly List<ToolStripMenuItem> slotItems = new List<ToolStripMenuItem>();
        private string menuMode = "";

        public MainForm(AppSettings cfg)
        {
            _cfg = cfg;
            Text = "Strata Monitor";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;

            _tray = new NotifyIcon();
            _tray.Icon = MakeIcon("offline", 0, 0);
            _tray.Text = "Strata Monitor";
            _tray.Visible = true;
            _tray.DoubleClick += delegate { OpenWeb(); };

            _menu = new ContextMenuStrip();
            _tray.ContextMenuStrip = _menu;
            BuildMenu("offline", new Snapshot());
            miStatus.Text = "ожидание данных…";

            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Start();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated) { CreateHandle(); value = false; }
            base.SetVisibleCore(value);
        }

        private void WorkerLoop()
        {
            while (!_stop)
            {
                int ms = (int)(_cfg.PollIntervalSec * 1000);
                if (ms < 1000) ms = 1000;
                Snapshot s = Poll();
                try
                {
                    if (IsHandleCreated) BeginInvoke((Action)delegate { Apply(s); });
                }
                catch { }
                Thread.Sleep(ms);
            }
        }

        private static HttpResult Get(string url, string key)
        {
            var res = new HttpResult();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 4000;
                req.ReadWriteTimeout = 5000;
                req.KeepAlive = false;
                req.UserAgent = "StrataTrayMonitor/1.0";
                req.Accept = "application/json";
                if (!string.IsNullOrEmpty(key)) req.Headers["Authorization"] = "Bearer " + key;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    res.Ok = true;
                    res.Status = (int)resp.StatusCode;
                    res.Body = sr.ReadToEnd();
                }
            }
            catch (WebException we)
            {
                var hr = we.Response as HttpWebResponse;
                if (hr != null)
                {
                    res.Status = (int)hr.StatusCode;
                    try { using (var sr = new StreamReader(hr.GetResponseStream(), Encoding.UTF8)) res.Body = sr.ReadToEnd(); } catch { }
                    if (res.Status == 401 || res.Status == 403) res.Err = "ключ API не принят (HTTP " + res.Status + ")";
                    else res.Err = "HTTP " + res.Status;
                }
                else res.Err = we.Message;
            }
            catch (Exception ex) { res.Err = ex.Message; }
            return res;
        }

        private Snapshot Poll()
        {
            var s = new Snapshot();
            var mr = Get(_cfg.Url + "/metrics", _cfg.ApiKey);
            var hr = Get(_cfg.Url + "/health", null);

            if (mr.Ok)
            {
                DtoMetrics m = null;
                try { m = Util.FromJson<DtoMetrics>(mr.Body); }
                catch (Exception ex) { Util.Log("parse /metrics: " + ex.Message); m = null; }
                if (m != null && m.live != null)
                {
                    var lv = m.live;
                    s.Online = true; s.HasMetrics = true;
                    s.LiveState = lv.state ?? "";
                    s.Phase = lv.phase ?? "";
                    s.TokS = lv.tok_s.GetValueOrDefault();
                    s.TokSMean = lv.tok_s_mean.GetValueOrDefault();
                    s.PrefillTokS = lv.prefill_tok_s_mean.GetValueOrDefault();
                    s.Running = lv.running.GetValueOrDefault();
                    s.Parallel = lv.parallel.GetValueOrDefault();
                    s.Queued = lv.queued.GetValueOrDefault();
                    s.Waiting = lv.waiting.GetValueOrDefault();
                    s.Reused = lv.reused.GetValueOrDefault();
                    s.Generated = lv.generated.GetValueOrDefault();
                    s.MaxTokens = lv.max_tokens.GetValueOrDefault();
                    s.PromptRead = lv.prompt_read.GetValueOrDefault(-1);
                    s.PromptTotal = lv.prompt_total.GetValueOrDefault(-1);
                    s.Slots = lv.slots;
                    s.Unloaded = s.LiveState == "unloaded";
                    s.CtxTokens = lv.prompt_tokens.GetValueOrDefault() + lv.generated.GetValueOrDefault();
                    if (m.engine != null)
                    {
                        s.Model = m.engine.model ?? "";
                        s.Version = m.engine.version ?? "";
                        if (m.engine.max_context.GetValueOrDefault() > 0) s.MaxContext = m.engine.max_context.Value;
                    }
                    if (m.hardware != null)
                    {
                        s.GpuUtil = m.hardware.gpu_util.GetValueOrDefault(-1);
                        s.GpuMemUsed = m.hardware.gpu_mem_used.GetValueOrDefault(-1);
                        s.GpuMemTotal = m.hardware.gpu_mem_total.GetValueOrDefault(-1);
                        s.GpuTemp = m.hardware.gpu_temp.GetValueOrDefault(-1);
                        s.GpuPower = m.hardware.gpu_power.GetValueOrDefault(-1);
                        s.Cpu = m.hardware.cpu.GetValueOrDefault(-1);
                    }
                    if (m.conversation_cache != null)
                    {
                        s.Parked = m.conversation_cache.parked.GetValueOrDefault();
                        s.CacheSlots = m.conversation_cache.slots.GetValueOrDefault();
                    }
                    if (s.CtxTokens <= 0 && s.Slots != null)
                    {
                        double held = 0;
                        foreach (var sl in s.Slots) held += sl.held_tokens.GetValueOrDefault();
                        s.CtxTokens = held;
                    }
                    return s;
                }
            }
            else if (mr.Status == 401 || mr.Status == 403) s.AuthError = true;

            if (hr.Ok)
            {
                DtoHealth h = null;
                try { h = Util.FromJson<DtoHealth>(hr.Body); } catch (Exception ex) { Util.Log("parse /health: " + ex.Message); }
                if (h != null && h.status == "ok")
                {
                    s.Online = true;
                    s.Model = h.model ?? "";
                    if (h.max_context.HasValue) s.MaxContext = h.max_context.Value;
                    s.Unloaded = !(h.loaded.GetValueOrDefault(true));
                    if (!s.HasMetrics && s.AuthError)
                    {
                        s.Error = "нет доступа к /metrics";
                        Util.Log("auth: /metrics закрыт (" + mr.Err + "), /health отвечает");
                    }
                    return s;
                }
            }

            s.Online = false;
            s.Error = hr.Err != "" ? hr.Err : mr.Err;
            if (_prevOnline) Util.Log("offline: " + s.Error);
            return s;
        }

        // ---------------- UI ----------------

        private void Apply(Snapshot s)
        {
            _tray.Text = Tooltip(s);

            int busy = (int)s.Running;
            if (busy == 0 && s.Slots != null) foreach (var sl in s.Slots) if (sl.state == "processing") busy++;
            int total = s.Slots != null && s.Slots.Count > 0 ? s.Slots.Count : (int)s.Parallel;
            string mode = s.Online ? (s.Unloaded ? "unloaded" : (s.LiveState == "reading" ? "reading" :
                (s.LiveState == "generating" ? ((s.Parallel > 0 && s.Running >= s.Parallel) ? "full" : "busy") : "idle"))) : "offline";
            string key = mode + ":" + busy.ToString(Util.Ci) + "/" + total.ToString(Util.Ci);
            if (key != _iconKey)
            {
                _iconKey = key;
                var old = _curIcon;
                _curIcon = MakeIcon(mode, busy, total);
                _tray.Icon = _curIcon;
                if (old != null) old.Dispose();
            }

            string menuModeNew = !s.Online ? "offline" : (!s.HasMetrics ? "health" : "full");
            if (menuModeNew != menuMode) BuildMenu(menuModeNew, s);
            else UpdateMenu(s);

            if (s.Online != _prevOnline)
            {
                if (_cfg.Notify)
                {
                    if (s.Online) _tray.ShowBalloonTip(2500, "Strata", "Сервер снова доступен", ToolTipIcon.Info);
                    else _tray.ShowBalloonTip(4000, "Strata", "Сервер недоступен: " + s.Error, ToolTipIcon.Warning);
                }
                _prevOnline = s.Online;
            }
            else if (s.Online && s.HasMetrics && s.Unloaded != _prevLoaded)
            {
                if (_cfg.Notify)
                {
                    if (s.Unloaded) _tray.ShowBalloonTip(3000, "Strata", "Модель выгружена", ToolTipIcon.Warning);
                    else _tray.ShowBalloonTip(2500, "Strata", "Модель загружена", ToolTipIcon.Info);
                }
                _prevLoaded = s.Unloaded;
            }
        }

        private string Tooltip(Snapshot s)
        {
            string t;
            if (!s.Online) t = "Strata: сервер недоступен · " + _cfg.Url;
            else if (s.Unloaded) t = "Strata: модель не загружена";
            else if (!s.HasMetrics)
            {
                t = "Strata: онлайн (" + (s.AuthError ? "нет доступа к метрикам" : "только /health") + ") · ctx " + Util.K(s.MaxContext);
            }
            else
            {
                var sb = new StringBuilder();
                sb.Append("Strata: ");
                sb.Append(StateRu(s));
                if (s.LiveState == "generating") sb.Append(" ").Append(s.TokS.ToString("0.#", Util.Ci)).Append(" t/s");
                else if (s.LiveState == "reading" && s.PromptTotal > 0)
                    sb.Append(" ").Append(((int)Util.ClampPct(s.PromptRead, s.PromptTotal)).ToString(Util.Ci)).Append("%");
                if (s.MaxContext > 0) sb.Append(" · ctx ").Append(Util.K(s.CtxTokens)).Append("/").Append(Util.K(s.MaxContext));
                if (s.Parallel > 0) sb.Append(" · слоты ").Append(((int)s.Running).ToString(Util.Ci)).Append("/").Append(((int)s.Parallel).ToString(Util.Ci));
                if (s.Queued > 0) sb.Append(" · очередь ").Append(((int)s.Queued).ToString(Util.Ci));
                if (s.GpuUtil >= 0) sb.Append(" · GPU ").Append(((int)s.GpuUtil).ToString(Util.Ci)).Append("%");
                if (s.GpuMemTotal > 0) sb.Append(" ").Append(Util.Gb(s.GpuMemUsed)).Append("/").Append(Util.Gb(s.GpuMemTotal)).Append("GB");
                t = sb.ToString();
            }
            t = t.Replace("\r", " ").Replace("\n", " ");
            if (t.Length > 60) t = t.Substring(0, 59) + "…";
            return t;
        }

        private static string StateRu(Snapshot s)
        {
            switch (s.LiveState)
            {
                case "generating": return "генерация";
                case "reading": return "чтение промпта";
                case "unloaded": return "не загружено";
                case "idle": return "ожидание";
                case "": return "онлайн";
                default: return s.LiveState;
            }
        }

        private static ToolStripMenuItem RO(string text)
        {
            var it = new ToolStripMenuItem(text);
            it.Enabled = false;
            return it;
        }

        private void BuildMenu(string mode, Snapshot s)
        {
            _menu.Items.Clear();
            slotItems.Clear();
            menuMode = mode;

            miStatus = RO("…");
            _menu.Items.Add(miStatus);
            miErr = RO("");
            miErr.Visible = false;
            _menu.Items.Add(miErr);

            if (mode == "full")
            {
                miSpeed = RO(""); _menu.Items.Add(miSpeed);
                miCtx = RO(""); _menu.Items.Add(miCtx);
                miGen = RO(""); _menu.Items.Add(miGen);
                miReused = RO(""); _menu.Items.Add(miReused);
                miSlots = RO(""); _menu.Items.Add(miSlots);
                if (s.Slots != null)
                {
                    foreach (var sl in s.Slots)
                    {
                        var it = RO("");
                        slotItems.Add(it);
                        _menu.Items.Add(it);
                    }
                }
                miQueue = RO(""); _menu.Items.Add(miQueue);
                miConv = RO(""); _menu.Items.Add(miConv);
                miGpu = RO(""); _menu.Items.Add(miGpu);
                miCpu = RO(""); _menu.Items.Add(miCpu);
            }

            miModel = RO("");
            miModel.Visible = false;
            _menu.Items.Add(miModel);

            _menu.Items.Add(new ToolStripSeparator());

            var legend = new ToolStripMenuItem("Как читать значок");
            legend.DropDownItems.Add(RO("Плашка со слоями: слой = слот (поток)"));
            legend.DropDownItems.Add(RO("Залитый слой = занятый поток (видно всегда)"));
            legend.DropDownItems.Add(RO("Янтарные слои: сервер читает промпт"));
            legend.DropDownItems.Add(RO("Оранжевые слои: генерация; все залиты = пик"));
            legend.DropDownItems.Add(RO("Зелёная кайма слоёв: ожидание"));
            legend.DropDownItems.Add(RO("Красная плашка с «!»: сервер недоступен"));
            legend.DropDownItems.Add(RO("Серые контуры: модель выгружена из памяти"));
            _menu.Items.Add(legend);

            _menu.Items.Add(new ToolStripSeparator());

            var miWeb = new ToolStripMenuItem("Открыть Strata в браузере");
            miWeb.Click += delegate { OpenWeb(); };
            _menu.Items.Add(miWeb);

            var miSet = new ToolStripMenuItem("Настройки…");
            miSet.Click += delegate { OpenSettings(); };
            _menu.Items.Add(miSet);

            var miAuto = new ToolStripMenuItem("Автозапуск");
            miAuto.Checked = IsAutostart();
            miAuto.Click += delegate
            {
                if (IsAutostart()) RemoveAutostart(); else SetAutostart();
                miAuto.Checked = IsAutostart();
            };
            _menu.Items.Add(miAuto);

            _menu.Items.Add(new ToolStripSeparator());

            var miQuit = new ToolStripMenuItem("Выход");
            miQuit.Click += delegate { Quit(); };
            _menu.Items.Add(miQuit);

            UpdateMenu(s);
        }

        private void UpdateMenu(Snapshot s)
        {
            if (miStatus == null) return;

            miStatus.Text = StateRu(s) + (s.Online && s.LiveState == "generating"
                ? " · " + s.TokS.ToString("0.#", Util.Ci) + " t/s" + (string.IsNullOrEmpty(s.Phase) ? "" : " · " + s.Phase)
                : "");

            if (menuMode == "full")
            {
                miErr.Visible = false;

                string dec = s.LiveState == "generating"
                    ? s.TokS.ToString("0.#", Util.Ci) + " t/s (средн. " + s.TokSMean.ToString("0.#", Util.Ci) + ")"
                    : "— (не генерирует)";
                miSpeed.Text = "Скорость: decode " + dec + " · prefill (средн.) "
                    + s.PrefillTokS.ToString("0", Util.Ci) + " t/s";

                miCtx.Visible = s.MaxContext > 0;
                if (miCtx.Visible)
                    miCtx.Text = "Контекст: " + Util.K(s.CtxTokens) + " / " + Util.K(s.MaxContext)
                        + " (" + ((int)Util.ClampPct(s.CtxTokens, s.MaxContext)).ToString(Util.Ci) + "%)";

                miGen.Visible = s.LiveState == "generating" && s.MaxTokens > 0;
                if (miGen.Visible)
                    miGen.Text = "Генерация: " + Util.K(s.Generated) + " / " + Util.K(s.MaxTokens) + " токенов";

                miReused.Visible = s.Reused > 0;
                if (miReused.Visible)
                    miReused.Text = "Повторного использования: " + Util.K(s.Reused) + " токенов";

                int totalSlots = s.Slots != null && s.Slots.Count > 0 ? s.Slots.Count : (int)s.Parallel;
                miSlots.Text = "Слоты: занято " + ((int)s.Running).ToString(Util.Ci) + " из " + totalSlots.ToString(Util.Ci);

                if (s.Slots != null && s.Slots.Count != slotItems.Count) { BuildMenu(menuMode, s); return; }
                if (s.Slots != null)
                {
                    for (int i = 0; i < s.Slots.Count; i++)
                    {
                        var sl = s.Slots[i];
                        string held = sl.held_tokens.GetValueOrDefault() > 0
                            ? Util.K(sl.held_tokens.Value) + " токенов в KV" : "KV пуст";
                        slotItems[i].Text = "  слот #" + ((int)sl.slot).ToString(Util.Ci) + ": " + held;
                    }
                }

                miQueue.Text = "Очередь: " + ((int)s.Queued).ToString(Util.Ci) + " · ждут: " + ((int)s.Waiting).ToString(Util.Ci);

                miConv.Visible = s.CacheSlots > 0;
                if (miConv.Visible)
                    miConv.Text = "Кэш бесед: " + ((int)s.Parked).ToString(Util.Ci) + " / " + ((int)s.CacheSlots).ToString(Util.Ci) + " припарковано";

                miGpu.Visible = s.GpuUtil >= 0;
                if (miGpu.Visible)
                    miGpu.Text = "GPU: " + ((int)s.GpuUtil).ToString(Util.Ci) + "%"
                        + (s.GpuMemTotal > 0 ? " · " + Util.Gb(s.GpuMemUsed) + "/" + Util.Gb(s.GpuMemTotal) + " GB" : "")
                        + (s.GpuTemp >= 0 ? " · " + ((int)s.GpuTemp).ToString(Util.Ci) + " °C" : "")
                        + (s.GpuPower >= 0 ? " · " + s.GpuPower.ToString("0", Util.Ci) + " W" : "");

                miCpu.Visible = s.Cpu >= 0;
                if (miCpu.Visible) miCpu.Text = "CPU сервера: " + ((int)s.Cpu).ToString(Util.Ci) + "%";

                miModel.Visible = !string.IsNullOrEmpty(s.Model);
                if (miModel.Visible)
                    miModel.Text = "Модель: " + s.Model + (string.IsNullOrEmpty(s.Version) ? "" : " · движок " + s.Version);
            }
            else if (menuMode == "health")
            {
                miErr.Visible = true;
                miErr.Text = s.AuthError ? "нет доступа к /metrics — проверьте ключ (Настройки…)"
                    : "метрики недоступны: " + (s.Error != "" ? s.Error : "только /health");
                miModel.Visible = !string.IsNullOrEmpty(s.Model);
                if (miModel.Visible)
                    miModel.Text = "Модель: " + s.Model + (s.MaxContext > 0 ? " · контекст " + Util.K(s.MaxContext) : "");
            }
            else if (menuMode == "offline")
            {
                miErr.Visible = true;
                miErr.Text = "ошибка: " + (s.Error != "" ? s.Error : "нет связи");
                miModel.Visible = false;
            }
        }

        private void OpenWeb()
        {
            try { Process.Start(_cfg.Url.TrimEnd('/') + "/#monitor"); }
            catch (Exception ex) { Util.Log("open web: " + ex.Message); }
        }

        private void OpenSettings()
        {
            using (var dlg = new SettingsForm(_cfg))
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    _cfg.Save();
                    Util.Log("настройки сохранены: " + _cfg.Url);
                }
            }
        }

        // ---------------- autostart (HKCU Run) ----------------

        private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string RunValue = "StrataMonitor";

        private static bool IsAutostart()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, false))
                    return k != null && k.GetValue(RunValue) != null;
            }
            catch { return false; }
        }

        private static void SetAutostart()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null) k.SetValue(RunValue, "\"" + Application.ExecutablePath + "\"");
            }
            catch (Exception ex) { Util.Log("autostart on: " + ex.Message); }
        }

        private static void RemoveAutostart()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null && k.GetValue(RunValue) != null) k.DeleteValue(RunValue);
            }
            catch (Exception ex) { Util.Log("autostart off: " + ex.Message); }
        }

        private void Quit()
        {
            _stop = true;
            _tray.Visible = false;
            Close();
        }

        // ---------------- icon drawing ----------------

        private static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            p.AddArc(x, y, r * 2, r * 2, 180, 90);
            p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
            p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static Icon MakeIcon(string mode, int busy, int total)
        {
            Color plate = Color.FromArgb(38, 50, 56);
            Color barOn = Color.FromArgb(255, 152, 0);
            Color stroke = Color.FromArgb(67, 160, 71);
            Color barOff = Color.FromArgb(69, 90, 100);

            if (mode == "offline") { plate = Color.FromArgb(183, 28, 28); }
            else if (mode == "unloaded") { plate = Color.FromArgb(69, 90, 100); stroke = Color.FromArgb(144, 164, 174); barOn = Color.FromArgb(144, 164, 174); }
            else if (mode == "reading") { barOn = Color.FromArgb(255, 193, 7); }
            else if (mode == "full") { barOn = Color.FromArgb(239, 108, 0); }

            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (var path = RoundRect(1, 1, 30, 30, 7))
                    {
                        using (var b = new SolidBrush(plate)) g.FillPath(b, path);
                        using (var p = new Pen(Color.FromArgb(90, 0, 0, 0), 1.5f)) g.DrawPath(p, path);
                    }

                    if (mode == "offline")
                    {
                        var rect = new RectangleF(0, 0, 32, 32);
                        using (var f = new Font("Segoe UI", 15, FontStyle.Bold))
                        {
                            var sf = new StringFormat();
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            g.DrawString("!", f, Brushes.White, rect, sf);
                        }
                    }
                    else
                    {
                        int n = total < 1 ? 2 : total;
                        bool many = n > 5;
                        if (many) n = 3;
                        float padY = 7f, gap = 3f;
                        float bh = (32f - 2f * padY - gap * (n - 1)) / n;
                        if (bh > 7f) bh = 7f;
                        int filled = busy;
                        if (many && total > 0) filled = (int)Math.Round(3.0 * busy / total);
                        if (filled > n) filled = n;
                        float y = padY;
                        for (int i = 0; i < n; i++)
                        {
                            var bar = new RectangleF(7, y, 18, bh);
                            bool on = (n - 1 - i) < filled;
                            if (on)
                            {
                                using (var b = new SolidBrush(barOn)) g.FillRectangle(b, bar);
                            }
                            else
                            {
                                using (var b = new SolidBrush(Color.FromArgb(140, barOff))) g.FillRectangle(b, bar);
                                using (var p = new Pen(Color.FromArgb(210, stroke), 1.2f)) g.DrawRectangle(p, bar.X, bar.Y, bar.Width, bar.Height);
                            }
                            y += bh + gap;
                        }
                        if (many && busy > 0)
                        {
                            using (var f = new Font("Segoe UI", 8, FontStyle.Bold))
                            {
                                var sf = new StringFormat();
                                sf.Alignment = StringAlignment.Far;
                                sf.LineAlignment = StringAlignment.Far;
                                g.DrawString(busy.ToString(Util.Ci), f, Brushes.White, new RectangleF(0, 0, 30, 30), sf);
                            }
                        }
                    }
                }
                IntPtr h = bmp.GetHicon();
                Icon ico = (Icon)Icon.FromHandle(h).Clone();
                Util.DestroyIcon(h);
                return ico;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _tray != null) _tray.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---------------- settings dialog ----------------

    public class SettingsForm : Form
    {
        private readonly AppSettings _cfg;
        private TextBox _url;
        private TextBox _key;
        private NumericUpDown _interval;
        private CheckBox _notify;

        public SettingsForm(AppSettings cfg)
        {
            _cfg = cfg;
            Text = "Настройки Strata Monitor";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 200);
            Font = new Font("Segoe UI", 9);

            var lUrl = new Label { Text = "URL сервера:", Left = 12, Top = 18, Width = 130 };
            _url = new TextBox { Left = 150, Top = 15, Width = 270, Text = cfg.Url };
            var lKey = new Label { Text = "API-ключ:", Left = 12, Top = 50, Width = 130 };
            _key = new TextBox { Left = 150, Top = 47, Width = 270, Text = cfg.ApiKey, UseSystemPasswordChar = true };
            var chkShow = new CheckBox { Text = "показать", Left = 424, Top = 48, Width = 60, AutoSize = true };
            chkShow.CheckedChanged += delegate { _key.UseSystemPasswordChar = !chkShow.Checked; };
            var lInt = new Label { Text = "Интервал, сек:", Left = 12, Top = 82, Width = 130 };
            _interval = new NumericUpDown { Left = 150, Top = 79, Width = 70, Minimum = 1, Maximum = 30, DecimalPlaces = 0, Value = (decimal)cfg.PollIntervalSec };
            _notify = new CheckBox { Text = "Уведомлять при потере/восстановлении связи", Left = 150, Top = 110, AutoSize = true, Checked = cfg.Notify };

            var btnOk = new Button { Text = "Сохранить", DialogResult = DialogResult.None, Left = 254, Top = 150, Width = 80 };
            var btnCancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, Left = 340, Top = 150, Width = 80 };
            btnOk.Click += delegate { OnOk(); };

            Controls.Add(lUrl); Controls.Add(_url);
            Controls.Add(lKey); Controls.Add(_key); Controls.Add(chkShow);
            Controls.Add(lInt); Controls.Add(_interval);
            Controls.Add(_notify);
            Controls.Add(btnOk); Controls.Add(btnCancel);
            AcceptButton = btnOk; CancelButton = btnCancel;
        }

        private void OnOk()
        {
            var url = _url.Text.Trim().TrimEnd('/');
            if (!url.StartsWith("http://") && !url.StartsWith("https://")) url = "http://" + url;
            _cfg.Url = url;
            _cfg.ApiKey = _key.Text.Trim();
            _cfg.PollIntervalSec = (double)_interval.Value;
            _cfg.Notify = _notify.Checked;
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    // ---------------- entry ----------------

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "StrataMonitor_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("Strata Monitor уже запущен (смотрите значок в трее).",
                        "Strata Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                { Util.Log("FATAL: " + e.ExceptionObject); };
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                { Util.Log("UI: " + e.Exception.Message); };

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var cfg = AppSettings.Load();
                Util.Log("запуск, сервер: " + cfg.Url + (string.IsNullOrEmpty(cfg.ApiKey) ? " (ключ пуст)" : " (ключ задан)"));
                Application.Run(new MainForm(cfg));
                Util.Log("выход");
            }
        }
    }
}
