/*
 * ============================================================================
 * Flash Decompiler — G-Code Converter & LAN Print Manager v3.0
 * ============================================================================
 *
 * PURPOSE:
 *   Lightweight standalone Windows 10/11 utility for FlashForge 3D printers:
 *   1. Converts .gcode files from Flash Studio Desktop (Orca-FlashForge) into
 *      FlashPrint 5 compatible format (M83 -> M82, Purge Line shift, G2/G3 -> G1).
 *   2. Monitors up to 8 FlashForge printers over local LAN (HTTP :8898 with
 *      automatic Legacy TCP :8899 fallback) with per-printer polling intervals
 *      and strict socket/connection cleanup to prevent printer overload.
 *   3. Directly uploads and prints .gcode, .3mf, and .gx files over LAN and
 *      supports Pause / Resume and Stop (with confirmation) controls.
 *   4. Crisp rectangular Windows Light / Dark theme (System, Light, or Dark),
 *      keyboard mnemonics (Alt+L/P/S/H or Alt+П/Н/О), screen-reader accessible
 *      names, tooltips on all controls, and GitHub release update checker.
 *
 * COMPATIBILITY:
 *   Windows 10 / 11, standard .NET Framework 4.x (C# 5 / csc.exe).
 *   Zero third-party dependencies (uses System.Web.Extensions.dll for JSON).
 * ============================================================================
 */

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Media;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace FlashDecompiler
{
    internal struct ConversionStats
    {
        public int PurgeLinesFixed;
        public int ExtrusionLinesConverted;
        public int ArcsLinearized;
        public int M83ReplacedCount;
        public int TotalModifiedLines;
    }

    // ========================================================================
    // Unified Windows Light / Dark Theme Palette (System / Light / Dark)
    // ========================================================================
    internal static class AppTheme
    {
        public static bool IsDark { get; private set; }

        public static Color WindowBg;
        public static Color SurfaceBg;
        public static Color CardBg;
        public static Color CardBorder;
        public static Color InputBg;
        public static Color TextPrimary;
        public static Color TextMuted;
        public static Color TrackBg;
        public static Color MenuBg;
        public static Color MenuHoverBg;
        public static Color SecondaryBtnBg;
        public static Color SecondaryBtnText;
        public static Color DisabledBtnBg;
        public static Color DisabledBtnText;

        public static readonly Color AccentBlue = Color.FromArgb(0, 120, 212);
        public static readonly Color AccentGreen = Color.FromArgb(16, 137, 62);
        public static readonly Color AccentOrange = Color.FromArgb(230, 110, 20);
        public static readonly Color AccentRed = Color.FromArgb(209, 52, 56);
        public static readonly Color AccentYellow = Color.FromArgb(216, 150, 0);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int WM_UPDATEUISTATE = 0x0128;
        private const int UIS_CLEAR = 2;
        private const int UISF_HIDEACCEL = 2;

        static AppTheme()
        {
            ApplyMode("system");
        }

        public static bool DetectSystemDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val != null)
                        {
                            int light;
                            if (int.TryParse(val.ToString(), out light))
                                return (light == 0);
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        public static void ApplyMode(string themeMode)
        {
            if (string.Equals(themeMode, "dark", StringComparison.OrdinalIgnoreCase)) IsDark = true;
            else if (string.Equals(themeMode, "light", StringComparison.OrdinalIgnoreCase)) IsDark = false;
            else IsDark = DetectSystemDark();

            if (IsDark)
            {
                WindowBg = Color.FromArgb(32, 32, 32);
                SurfaceBg = Color.FromArgb(43, 43, 43);
                CardBg = Color.FromArgb(43, 43, 43);
                CardBorder = Color.FromArgb(68, 68, 68);
                InputBg = Color.FromArgb(51, 51, 51);
                TextPrimary = Color.FromArgb(243, 243, 243);
                TextMuted = Color.FromArgb(170, 170, 170);
                TrackBg = Color.FromArgb(62, 62, 62);
                MenuBg = Color.FromArgb(40, 40, 40);
                MenuHoverBg = Color.FromArgb(62, 62, 62);
                SecondaryBtnBg = Color.FromArgb(56, 56, 56);
                SecondaryBtnText = Color.FromArgb(243, 243, 243);
                DisabledBtnBg = Color.FromArgb(48, 48, 48);
                DisabledBtnText = Color.FromArgb(118, 118, 118);
            }
            else
            {
                WindowBg = Color.FromArgb(243, 243, 243);
                SurfaceBg = Color.FromArgb(255, 255, 255);
                CardBg = Color.FromArgb(255, 255, 255);
                CardBorder = Color.FromArgb(215, 215, 215);
                InputBg = Color.FromArgb(255, 255, 255);
                TextPrimary = Color.FromArgb(26, 26, 26);
                TextMuted = Color.FromArgb(102, 102, 102);
                TrackBg = Color.FromArgb(228, 228, 228);
                MenuBg = Color.FromArgb(255, 255, 255);
                MenuHoverBg = Color.FromArgb(232, 232, 232);
                SecondaryBtnBg = Color.FromArgb(232, 232, 232);
                SecondaryBtnText = Color.FromArgb(26, 26, 26);
                DisabledBtnBg = Color.FromArgb(218, 218, 218);
                DisabledBtnText = Color.FromArgb(140, 140, 140);
            }
        }

        public static void ApplyTitleBarTheme(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;
            try
            {
                int useDark = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }
            }
            catch { }
        }

        public static void EnableAlwaysShowKeyboardCues(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;
            try
            {
                SendMessage(form.Handle, WM_UPDATEUISTATE, new IntPtr((UISF_HIDEACCEL << 16) | UIS_CLEAR), IntPtr.Zero);
            }
            catch { }
        }
    }

    internal class ThemedMenuColorTable : ProfessionalColorTable
    {
        public override Color MenuStripGradientBegin { get { return AppTheme.MenuBg; } }
        public override Color MenuStripGradientEnd { get { return AppTheme.MenuBg; } }
        public override Color ToolStripDropDownBackground { get { return AppTheme.SurfaceBg; } }
        public override Color ImageMarginGradientBegin { get { return AppTheme.SurfaceBg; } }
        public override Color ImageMarginGradientMiddle { get { return AppTheme.SurfaceBg; } }
        public override Color ImageMarginGradientEnd { get { return AppTheme.SurfaceBg; } }
        public override Color MenuBorder { get { return AppTheme.CardBorder; } }
        public override Color MenuItemBorder { get { return AppTheme.CardBorder; } }
        public override Color MenuItemSelected { get { return AppTheme.MenuHoverBg; } }
        public override Color MenuItemSelectedGradientBegin { get { return AppTheme.MenuHoverBg; } }
        public override Color MenuItemSelectedGradientEnd { get { return AppTheme.MenuHoverBg; } }
        public override Color MenuItemPressedGradientBegin { get { return AppTheme.MenuHoverBg; } }
        public override Color MenuItemPressedGradientEnd { get { return AppTheme.MenuHoverBg; } }
    }

    internal class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        public ThemedMenuRenderer() : base(new ThemedMenuColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = AppTheme.TextPrimary;
            e.TextFormat &= ~TextFormatFlags.HidePrefix;
            base.OnRenderItemText(e);
        }
    }

    // ========================================================================
    // User Settings stored in HKEY_CURRENT_USER\Software\FlashDecompiler
    // ========================================================================
    internal class AppSettings
    {
        private const string RegistryPath = @"Software\FlashDecompiler";
        private const string KeyEnablePurgeFix = "EnablePurgeFix";
        private const string KeyPurgeShiftMm = "PurgeShiftMm";
        private const string KeyEnableArcFix = "EnableArcFix";
        private const string KeyLanguage = "Language";
        private const string KeyThemeMode = "ThemeMode";
        private const string KeyAutoCheckUpdates = "AutoCheckUpdates";

        public bool EnablePurgeFix;
        public decimal PurgeShiftMm;
        public bool EnableArcFix;
        public string Language;
        public string ThemeMode; // "system", "dark", "light"
        public bool AutoCheckUpdates;

        public AppSettings()
        {
            EnablePurgeFix = true;
            PurgeShiftMm = 5.0m; // Default 5 mm inward shift (-110 -> -105 mm)
            EnableArcFix = true;
            Language = string.Empty;
            ThemeMode = "system";
            AutoCheckUpdates = false;
        }

        public bool ResolveIsRussian()
        {
            if (string.Equals(Language, "ru", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(Language, "en", StringComparison.OrdinalIgnoreCase)) return false;
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);
        }

        public static AppSettings Load()
        {
            AppSettings settings = new AppSettings();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
                {
                    if (key != null)
                    {
                        object enableObj = key.GetValue(KeyEnablePurgeFix);
                        if (enableObj != null)
                        {
                            int v;
                            if (int.TryParse(enableObj.ToString(), out v)) settings.EnablePurgeFix = (v != 0);
                        }

                        object arcObj = key.GetValue(KeyEnableArcFix);
                        if (arcObj != null)
                        {
                            int v;
                            if (int.TryParse(arcObj.ToString(), out v)) settings.EnableArcFix = (v != 0);
                        }

                        object updObj = key.GetValue(KeyAutoCheckUpdates);
                        if (updObj != null)
                        {
                            int v;
                            if (int.TryParse(updObj.ToString(), out v)) settings.AutoCheckUpdates = (v != 0);
                        }

                        object shiftObj = key.GetValue(KeyPurgeShiftMm);
                        if (shiftObj != null)
                        {
                            decimal parsedShift;
                            if (decimal.TryParse(shiftObj.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsedShift))
                            {
                                if (parsedShift >= 0.0m && parsedShift <= 30.0m) settings.PurgeShiftMm = parsedShift;
                            }
                        }

                        object langObj = key.GetValue(KeyLanguage);
                        if (langObj != null)
                        {
                            string s = langObj.ToString().Trim().ToLowerInvariant();
                            if (s == "ru" || s == "en") settings.Language = s;
                        }

                        object themeObj = key.GetValue(KeyThemeMode);
                        if (themeObj != null)
                        {
                            string s = themeObj.ToString().Trim().ToLowerInvariant();
                            if (s == "system" || s == "dark" || s == "light") settings.ThemeMode = s;
                        }
                    }
                }
            }
            catch { }
            return settings;
        }

        public void Save()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
                {
                    if (key != null)
                    {
                        key.SetValue(KeyEnablePurgeFix, EnablePurgeFix ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue(KeyEnableArcFix, EnableArcFix ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue(KeyAutoCheckUpdates, AutoCheckUpdates ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue(KeyPurgeShiftMm, PurgeShiftMm.ToString("0.##", CultureInfo.InvariantCulture), RegistryValueKind.String);
                        key.SetValue(KeyThemeMode, ThemeMode ?? "system", RegistryValueKind.String);
                        if (!string.IsNullOrEmpty(Language))
                            key.SetValue(KeyLanguage, Language, RegistryValueKind.String);
                    }
                }
            }
            catch { }
        }
    }

    // ========================================================================
    // GitHub Release Update Checker
    // ========================================================================
    internal class UpdateCheckResult
    {
        public bool Ok;
        public bool HasUpdate;
        public string LatestVersion;
        public string ReleaseUrl;
        public string ErrorMessage;
    }

    internal static class GitHubUpdater
    {
        public const string CurrentVersion = "3.0";
        public const string ProjectUrl = "https://github.com/micha1l-31337/FlashForge-Decompiler";
        public const string ApiLatestReleaseUrl = "https://api.github.com/repos/micha1l-31337/FlashForge-Decompiler/releases/latest";
        public const string AuthorEmail = "info@wwwhome.ru";
        public const string AuthorEmailUrl = "mailto:info@wwwhome.ru";

        public static UpdateCheckResult CheckForUpdates()
        {
            UpdateCheckResult res = new UpdateCheckResult();
            res.ReleaseUrl = ProjectUrl + "/releases";
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiLatestReleaseUrl);
                req.Method = "GET";
                req.KeepAlive = false;
                req.UserAgent = "FlashDecompiler/" + CurrentVersion;
                req.Accept = "application/vnd.github.v3+json";
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> obj = ser.DeserializeObject(json) as Dictionary<string, object>;
                    if (obj != null)
                    {
                        object tagObj, urlObj;
                        string tag = (obj.TryGetValue("tag_name", out tagObj) && tagObj != null) ? tagObj.ToString().Trim() : string.Empty;
                        if (obj.TryGetValue("html_url", out urlObj) && urlObj != null && !string.IsNullOrEmpty(urlObj.ToString()))
                            res.ReleaseUrl = urlObj.ToString().Trim();

                        string cleanTag = tag.TrimStart('v', 'V');
                        res.LatestVersion = cleanTag;
                        res.Ok = true;
                        res.HasUpdate = IsNewerVersion(cleanTag, CurrentVersion);
                        return res;
                    }
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null) { try { wex.Response.Close(); } catch { } }
                res.Ok = false;
                res.ErrorMessage = wex.Message;
            }
            catch (Exception ex)
            {
                res.Ok = false;
                res.ErrorMessage = ex.Message;
            }
            return res;
        }

        private static bool IsNewerVersion(string latestStr, string currentStr)
        {
            try
            {
                Version vLatest = ParseSafeVersion(latestStr);
                Version vCurrent = ParseSafeVersion(currentStr);
                return vLatest > vCurrent;
            }
            catch
            {
                return false;
            }
        }

        private static Version ParseSafeVersion(string raw)
        {
            Match m = Regex.Match(raw ?? string.Empty, @"(\d+(?:\.\d+){0,3})");
            if (!m.Success) return new Version(0, 0);
            string s = m.Groups[1].Value;
            if (!s.Contains(".")) s += ".0";
            return new Version(s);
        }

        public static void OpenUrl(string url)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = url;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }
    }

    // ========================================================================
    // Printer Configuration Storage (%AppData%\FlashDecompiler\printers.json)
    // ========================================================================
    public class PrinterConfig
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string IpAddress { get; set; }
        public string SerialNumber { get; set; }
        public string CheckCode { get; set; }
        public int PollIntervalSeconds { get; set; }

        public PrinterConfig()
        {
            Id = Guid.NewGuid().ToString();
            Name = string.Empty;
            IpAddress = string.Empty;
            SerialNumber = string.Empty;
            CheckCode = string.Empty;
            PollIntervalSeconds = 15;
        }

        public string DisplayNameOnly()
        {
            if (!string.IsNullOrEmpty(Name)) return Name;
            if (!string.IsNullOrEmpty(IpAddress)) return IpAddress;
            return "Printer";
        }

        public override string ToString()
        {
            string display = DisplayNameOnly();
            if (!string.IsNullOrEmpty(IpAddress) && !string.Equals(display, IpAddress, StringComparison.OrdinalIgnoreCase))
                return string.Format("{0} ({1})", display, IpAddress);
            return display;
        }
    }

    public class PrinterStoreData
    {
        public string LastSelectedPrinterId { get; set; }
        public List<PrinterConfig> Printers { get; set; }

        public PrinterStoreData()
        {
            LastSelectedPrinterId = string.Empty;
            Printers = new List<PrinterConfig>();
        }
    }

    internal static class PrinterStorage
    {
        public const int MaxPrinters = 8;

        private static string GetFilePath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "FlashDecompiler");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return Path.Combine(dir, "printers.json");
        }

        public static PrinterStoreData Load()
        {
            try
            {
                string path = GetFilePath();
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    PrinterStoreData data = ser.Deserialize<PrinterStoreData>(json);
                    if (data != null)
                    {
                        if (data.Printers == null) data.Printers = new List<PrinterConfig>();
                        for (int i = 0; i < data.Printers.Count; i++)
                        {
                            int s = data.Printers[i].PollIntervalSeconds;
                            if (s != 15 && s != 60 && s != 300) data.Printers[i].PollIntervalSeconds = 15;
                        }
                        return data;
                    }
                }
            }
            catch { }
            return new PrinterStoreData();
        }

        public static void Save(PrinterStoreData data)
        {
            try
            {
                string path = GetFilePath();
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(data);
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    // ========================================================================
    // FlashForge LAN Protocol (HTTP :8898 + Legacy TCP :8899 Fallback)
    // All HTTP requests use KeepAlive=false and strictly dispose responses/sockets
    // ========================================================================
    internal class PrinterTelemetry
    {
        public bool Connected;
        public string Status;
        public string PrinterName;
        public string FileName;
        public double? ProgressPercent;
        public double? WeightGrams;
        public int? RemainingSeconds;
        public int? DurationSeconds;
        public int? CurrentLayer;
        public int? TotalLayers;
        public double? NozzleTemp;
        public double? NozzleTarget;
        public double? BedTemp;
        public double? BedTarget;
        public string ErrorMessage;
        public string CameraStreamUrl;

        public PrinterTelemetry()
        {
            Connected = false;
            Status = "offline";
            PrinterName = string.Empty;
            FileName = string.Empty;
            ErrorMessage = string.Empty;
            CameraStreamUrl = string.Empty;
        }
    }

    internal class CommandResult
    {
        public bool Ok;
        public string Message;
    }

    internal class PrinterTestResult
    {
        public bool Ok;
        public string Transport;
        public int ErrorCode;
        public string RawMessage;
        public string UserMessage;
        public string DetectedName;
    }

    // ========================================================================
    // In-Memory Debug Store (Last Raw JSON / TCP Payload per Printer)
    // ========================================================================
    internal class PrinterDebugRecord
    {
        public string PrinterId;
        public string PrinterName;
        public string IpAddress;
        public DateTime Timestamp;
        public string Transport;
        public int HttpStatusCode;
        public string RawPayload;
        public string ErrorText;
    }

    internal static class DebugStore
    {
        private static readonly object SyncLock = new object();
        private static readonly Dictionary<string, PrinterDebugRecord> Records = new Dictionary<string, PrinterDebugRecord>(StringComparer.OrdinalIgnoreCase);

        public static void Record(PrinterConfig printer, string transport, int httpCode, string rawPayload, string errorText)
        {
            if (printer == null || string.IsNullOrEmpty(printer.Id)) return;
            lock (SyncLock)
            {
                PrinterDebugRecord rec = new PrinterDebugRecord();
                rec.PrinterId = printer.Id;
                rec.PrinterName = printer.DisplayNameOnly();
                rec.IpAddress = printer.IpAddress ?? string.Empty;
                rec.Timestamp = DateTime.Now;
                rec.Transport = transport ?? string.Empty;
                rec.HttpStatusCode = httpCode;
                rec.RawPayload = rawPayload ?? string.Empty;
                rec.ErrorText = errorText ?? string.Empty;
                Records[printer.Id] = rec;
            }
        }

        public static PrinterDebugRecord Get(string printerId)
        {
            if (string.IsNullOrEmpty(printerId)) return null;
            lock (SyncLock)
            {
                PrinterDebugRecord rec;
                if (Records.TryGetValue(printerId, out rec)) return rec;
                return null;
            }
        }

        private static string HtmlEncode(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        private static void FlattenJsonObject(object obj, string prefix, List<KeyValuePair<string, string>> rows)
        {
            if (obj == null)
            {
                rows.Add(new KeyValuePair<string, string>(prefix, "null"));
                return;
            }

            Dictionary<string, object> dict = obj as Dictionary<string, object>;
            if (dict != null)
            {
                List<string> keys = new List<string>(dict.Keys);
                keys.Sort(StringComparer.OrdinalIgnoreCase);

                // Primitive keys first, then nested objects/arrays
                List<string> nestedKeys = new List<string>();
                for (int i = 0; i < keys.Count; i++)
                {
                    string k = keys[i];
                    object v = dict[k];
                    if (v is Dictionary<string, object> || v is object[])
                    {
                        nestedKeys.Add(k);
                    }
                    else
                    {
                        string fullKey = string.IsNullOrEmpty(prefix) ? k : (prefix + "." + k);
                        string valStr = FormatJsonPrimitive(v);
                        rows.Add(new KeyValuePair<string, string>(fullKey, valStr));
                    }
                }
                for (int i = 0; i < nestedKeys.Count; i++)
                {
                    string k = nestedKeys[i];
                    string fullKey = string.IsNullOrEmpty(prefix) ? k : (prefix + "." + k);
                    FlattenJsonObject(dict[k], fullKey, rows);
                }
                return;
            }

            object[] arr = obj as object[];
            if (arr != null)
            {
                if (arr.Length == 0)
                {
                    rows.Add(new KeyValuePair<string, string>(prefix, "[]"));
                }
                else
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        FlattenJsonObject(arr[i], prefix + "[" + i + "]", rows);
                    }
                }
                return;
            }

            rows.Add(new KeyValuePair<string, string>(prefix, FormatJsonPrimitive(obj)));
        }

        private static string FormatJsonPrimitive(object val)
        {
            if (val == null) return "null";
            if (val is bool) return ((bool)val) ? "true" : "false";
            if (val is double || val is float || val is decimal)
                return Convert.ToString(val, CultureInfo.InvariantCulture);
            return val.ToString();
        }

        private static bool TryParseJsonRows(string rawPayload, out List<KeyValuePair<string, string>> rows)
        {
            rows = null;
            if (string.IsNullOrEmpty(rawPayload)) return false;
            string trimmed = rawPayload.Trim();
            if (!trimmed.StartsWith("{") && !trimmed.StartsWith("[")) return false;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                object parsed = ser.DeserializeObject(trimmed);
                if (parsed == null) return false;
                rows = new List<KeyValuePair<string, string>>();
                FlattenJsonObject(parsed, string.Empty, rows);
                return rows.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public static string BuildReportHtml(out string clipboardText, out DateTime generatedAt)
        {
            DateTime now = DateTime.Now;
            generatedAt = now;

            PrinterStoreData store = PrinterStorage.Load();
            AppSettings settings = AppSettings.Load();
            Rectangle screenBounds = Screen.PrimaryScreen.Bounds;

            bool dark = AppTheme.IsDark;
            string bg = dark ? "#1e1e1e" : "#f3f3f3";
            string fg = dark ? "#e8e8e8" : "#1a1a1a";
            string cardBg = dark ? "#2a2a2a" : "#ffffff";
            string border = dark ? "#444444" : "#d4d4d4";
            string subBorder = dark ? "#383838" : "#e6e6e6";
            string zebraBg = dark ? "#242424" : "#f8f9fa";
            string muted = dark ? "#aaaaaa" : "#666666";
            string accent = dark ? "#60a5fa" : "#0078d4";
            string preBg = dark ? "#161616" : "#f5f6f8";
            string btnBg = dark ? "#383838" : "#e8e8e8";
            string btnFg = dark ? "#f3f3f3" : "#1a1a1a";

            StringBuilder txt = new StringBuilder();
            txt.AppendLine("=== Flash Decompiler Debug Information ===");
            txt.AppendLine("Generated: " + now.ToString("yyyy-MM-dd HH:mm:ss"));
            txt.AppendLine("App Version: v" + GitHubUpdater.CurrentVersion);
            txt.AppendLine("OS Version: " + Environment.OSVersion.ToString() + (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)"));
            txt.AppendLine(".NET Runtime: " + Environment.Version.ToString());
            txt.AppendLine("Screen: " + screenBounds.Width + "x" + screenBounds.Height);
            txt.AppendLine("Theme: " + (settings.ThemeMode ?? "system") + " (Dark=" + AppTheme.IsDark + ")");
            txt.AppendLine("Language: " + (Program.IsRussian ? "ru" : "en"));
            txt.AppendLine("Saved Printers: " + store.Printers.Count);
            txt.AppendLine();

            StringBuilder html = new StringBuilder();
            html.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'><title>Flash Decompiler Debug Information</title><style>");
            html.AppendFormat("body{{font-family:'Segoe UI',sans-serif;background:{0};color:{1};margin:18px;line-height:1.45;font-size:13px;}}\n", bg, fg);
            html.AppendFormat("h1{{color:{0};border-bottom:1px solid {1};padding-bottom:8px;margin-top:0;font-size:18px;}}\n", accent, border);
            html.AppendFormat("h2{{color:{0};margin-top:20px;margin-bottom:10px;font-size:15px;}}\n", fg);
            html.AppendFormat(".card{{background:{0};border:1px solid {1};padding:12px 14px;margin-bottom:14px;}}\n", cardBg, border);
            html.AppendLine("table{border-collapse:collapse;width:100%;font-size:12.5px;}");
            html.AppendFormat("td,th{{padding:5px 8px;border-bottom:1px solid {0};vertical-align:top;text-align:left;}}\n", subBorder);
            html.AppendFormat("td.k{{width:210px;color:{0};font-weight:bold;}}\n", muted);
            html.AppendFormat(".jtbl{{margin-top:10px;border:1px solid {0};}}\n", border);
            html.AppendFormat(".jtbl th{{background:{0};color:{1};font-size:12px;}}\n", zebraBg, muted);
            html.AppendFormat(".jtbl tr.alt td{{background:{0};}}\n", zebraBg);
            html.AppendLine(".jtbl td.jk{width:240px;font-family:Consolas,monospace;font-size:12px;word-break:break-word;}");
            html.AppendLine(".jtbl td.jv{font-family:Consolas,monospace;font-size:12px;word-break:break-all;}");
            html.AppendFormat("pre{{background:{0};border:1px solid {1};padding:10px;overflow-x:auto;font-family:Consolas,monospace;font-size:12px;white-space:pre-wrap;word-break:break-all;margin-top:10px;}}\n", preBg, border);
            html.AppendLine(".actions{margin-top:10px;}");
            html.AppendFormat(".btn-raw{{display:inline-block;padding:6px 14px;background:{0};color:{1};border:1px solid {2};text-decoration:none;font-weight:bold;font-size:12px;cursor:pointer;}}\n", btnBg, btnFg, border);
            html.AppendFormat(".btn-raw:hover{{background:{0};color:#ffffff;border-color:{0};}}\n", accent);
            html.AppendLine("</style></head><body>");

            html.AppendLine("<h1>Flash Decompiler v" + GitHubUpdater.CurrentVersion + " — Debug Information</h1>");
            html.AppendLine("<div class='card'><table>");
            html.AppendLine("<tr><td class='k'>Generated</td><td>" + HtmlEncode(now.ToString("yyyy-MM-dd HH:mm:ss")) + "</td></tr>");
            html.AppendLine("<tr><td class='k'>Operating System</td><td>" + HtmlEncode(Environment.OSVersion.ToString() + (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)")) + "</td></tr>");
            html.AppendLine("<tr><td class='k'>.NET Framework CLR</td><td>" + HtmlEncode(Environment.Version.ToString()) + "</td></tr>");
            html.AppendLine("<tr><td class='k'>Screen Resolution</td><td>" + screenBounds.Width + " x " + screenBounds.Height + "</td></tr>");
            html.AppendLine("<tr><td class='k'>Theme / Language</td><td>" + HtmlEncode((settings.ThemeMode ?? "system") + " (Dark=" + AppTheme.IsDark + ") / " + (Program.IsRussian ? "ru" : "en")) + "</td></tr>");
            html.AppendLine("<tr><td class='k'>Saved Printers</td><td>" + store.Printers.Count + "</td></tr>");
            html.AppendLine("</table></div>");

            html.AppendLine("<h2>" + HtmlEncode(Strings.DbgPrintersSectionTitle) + "</h2>");
            if (store.Printers.Count == 0)
            {
                txt.AppendLine("(No printers configured)");
                html.AppendLine("<div class='card'>No printers configured.</div>");
            }
            else
            {
                for (int i = 0; i < store.Printers.Count; i++)
                {
                    PrinterConfig p = store.Printers[i];
                    PrinterDebugRecord rec = Get(p.Id);
                    txt.AppendLine(string.Format("--- Printer #{0}: {1} ({2}) ---", i + 1, p.DisplayNameOnly(), p.IpAddress));
                    txt.AppendLine("Poll Interval: " + p.PollIntervalSeconds + "s | SN set: " + (!string.IsNullOrEmpty(p.SerialNumber)) + " | CheckCode set: " + (!string.IsNullOrEmpty(p.CheckCode)));

                    html.AppendLine("<div class='card'>");
                    html.AppendLine("<table>");
                    html.AppendLine("<tr><td class='k'>Printer #" + (i + 1) + "</td><td><b>" + HtmlEncode(p.DisplayNameOnly()) + "</b> (" + HtmlEncode(p.IpAddress) + ")</td></tr>");
                    html.AppendLine("<tr><td class='k'>Poll Interval</td><td>" + p.PollIntervalSeconds + " sec</td></tr>");

                    if (rec != null)
                    {
                        txt.AppendLine("Last Poll: " + rec.Timestamp.ToString("yyyy-MM-dd HH:mm:ss") + " | Transport: " + rec.Transport + " | HTTP Code: " + rec.HttpStatusCode);
                        if (!string.IsNullOrEmpty(rec.ErrorText)) txt.AppendLine("Error: " + rec.ErrorText);
                        txt.AppendLine("Raw Payload:");
                        txt.AppendLine(string.IsNullOrEmpty(rec.RawPayload) ? "(empty)" : rec.RawPayload);

                        html.AppendLine("<tr><td class='k'>Last Poll</td><td>" + HtmlEncode(rec.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")) + " | " + HtmlEncode(rec.Transport) + " (HTTP " + rec.HttpStatusCode + ")</td></tr>");
                        if (!string.IsNullOrEmpty(rec.ErrorText))
                            html.AppendLine("<tr><td class='k'>Error</td><td>" + HtmlEncode(rec.ErrorText) + "</td></tr>");
                        html.AppendLine("</table>");

                        List<KeyValuePair<string, string>> jsonRows;
                        if (TryParseJsonRows(rec.RawPayload, out jsonRows))
                        {
                            html.AppendLine("<table class='jtbl'>");
                            html.AppendLine("<tr><th>" + HtmlEncode(Strings.DbgColParameter) + "</th><th>" + HtmlEncode(Strings.DbgColValue) + "</th></tr>");
                            for (int r = 0; r < jsonRows.Count; r++)
                            {
                                string rowCls = (r % 2 == 1) ? " class='alt'" : string.Empty;
                                html.AppendLine("<tr" + rowCls + "><td class='jk'>" + HtmlEncode(jsonRows[r].Key) + "</td><td class='jv'>" + HtmlEncode(jsonRows[r].Value) + "</td></tr>");
                            }
                            html.AppendLine("</table>");
                        }
                        else
                        {
                            html.AppendLine("<pre>" + HtmlEncode(string.IsNullOrEmpty(rec.RawPayload) ? "(empty)" : rec.RawPayload) + "</pre>");
                        }

                        if (!string.IsNullOrEmpty(rec.RawPayload))
                        {
                            html.AppendLine("<div class='actions'><a class='btn-raw' href='app://copyraw/" + Uri.EscapeDataString(p.Id) + "'>" + HtmlEncode(Strings.BtnCopyRawJson) + "</a></div>");
                        }
                    }
                    else
                    {
                        txt.AppendLine("Last Poll: (not polled yet in this session)");
                        html.AppendLine("<tr><td class='k'>Last Poll</td><td>Not polled yet in this session</td></tr>");
                        html.AppendLine("</table>");
                    }
                    html.AppendLine("</div>");
                    txt.AppendLine();
                }
            }

            html.AppendLine("</body></html>");
            clipboardText = txt.ToString();
            return html.ToString();
        }

        public static string SaveHtmlToAppFolder(string htmlContent, DateTime timestamp)
        {
            string fileName = "debug_information_" + timestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".html";
            string filePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName);
            File.WriteAllText(filePath, htmlContent ?? string.Empty, new UTF8Encoding(false));
            return filePath;
        }
    }

    // ========================================================================
    // Model Thumbnail Extractor (.3mf ZIP, .gcode Base64, Printer HTTP /gcodeThumb)
    // ========================================================================
    internal static class ThumbnailHelper
    {
        public static byte[] ExtractFromLocalFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            string ext = Path.GetExtension(filePath);
            if (string.Equals(ext, ".3mf", StringComparison.OrdinalIgnoreCase))
                return ExtractFrom3mf(filePath);
            if (string.Equals(ext, ".gcode", StringComparison.OrdinalIgnoreCase))
                return ExtractFromGcode(filePath);
            return null;
        }

        private static byte[] ExtractFromGcode(string filePath)
        {
            try
            {
                byte[] bestBytes = null;
                using (StreamReader sr = new StreamReader(filePath, Encoding.UTF8))
                {
                    bool inThumb = false;
                    StringBuilder b64 = new StringBuilder();
                    int lineCount = 0;
                    string line;
                    while ((line = sr.ReadLine()) != null && lineCount < 15000)
                    {
                        lineCount++;
                        string trimmed = line.Trim();
                        if (!inThumb)
                        {
                            if (trimmed.StartsWith("; thumbnail begin", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith(";thumbnail begin", StringComparison.OrdinalIgnoreCase))
                            {
                                inThumb = true;
                                b64.Length = 0;
                            }
                        }
                        else
                        {
                            if (trimmed.StartsWith("; thumbnail end", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith(";thumbnail end", StringComparison.OrdinalIgnoreCase))
                            {
                                inThumb = false;
                                try
                                {
                                    byte[] decoded = Convert.FromBase64String(b64.ToString());
                                    if (decoded.Length > 32 && (bestBytes == null || decoded.Length > bestBytes.Length))
                                        bestBytes = decoded;
                                }
                                catch { }
                            }
                            else if (trimmed.StartsWith(";"))
                            {
                                b64.Append(trimmed.Substring(1).Trim());
                            }
                        }
                    }
                }
                return bestBytes;
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ExtractFrom3mf(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 22) return null;
                    int tailLen = (int)Math.Min(fs.Length, 65557L);
                    byte[] tail = new byte[tailLen];
                    fs.Seek(fs.Length - tailLen, SeekOrigin.Begin);
                    int readTail = fs.Read(tail, 0, tailLen);
                    int eocdPos = -1;
                    for (int i = readTail - 22; i >= 0; i--)
                    {
                        if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                        {
                            eocdPos = i;
                            break;
                        }
                    }
                    if (eocdPos < 0) return null;

                    uint cdSize = BitConverter.ToUInt32(tail, eocdPos + 12);
                    uint cdOffset = BitConverter.ToUInt32(tail, eocdPos + 16);
                    if (cdSize == 0 || (long)cdOffset + (long)cdSize > fs.Length) return null;

                    fs.Seek(cdOffset, SeekOrigin.Begin);
                    byte[] cd = new byte[cdSize];
                    int cdRead = 0;
                    while (cdRead < (int)cdSize)
                    {
                        int n = fs.Read(cd, cdRead, (int)cdSize - cdRead);
                        if (n <= 0) break;
                        cdRead += n;
                    }

                    uint bestScore = 0;
                    ushort bestMethod = 0;
                    uint bestCompSize = 0;
                    uint bestLocalOffset = 0;

                    int pos = 0;
                    while (pos + 46 <= cdRead)
                    {
                        if (cd[pos] != 0x50 || cd[pos + 1] != 0x4B || cd[pos + 2] != 0x01 || cd[pos + 3] != 0x02)
                            break;

                        ushort method = BitConverter.ToUInt16(cd, pos + 10);
                        uint compSize = BitConverter.ToUInt32(cd, pos + 20);
                        uint uncompSize = BitConverter.ToUInt32(cd, pos + 24);
                        ushort nameLen = BitConverter.ToUInt16(cd, pos + 28);
                        ushort extraLen = BitConverter.ToUInt16(cd, pos + 30);
                        ushort commentLen = BitConverter.ToUInt16(cd, pos + 32);
                        uint localOffset = BitConverter.ToUInt32(cd, pos + 42);

                        if (pos + 46 + nameLen > cdRead) break;
                        string entryName = Encoding.UTF8.GetString(cd, pos + 46, nameLen);

                        if ((method == 0 || method == 8) && compSize > 0 && uncompSize < 10 * 1024 * 1024 &&
                            entryName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                            entryName.IndexOf("no_light", StringComparison.OrdinalIgnoreCase) < 0 &&
                            entryName.IndexOf("top_", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            uint score = uncompSize;
                            if (entryName.IndexOf("plate_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                entryName.IndexOf("thumbnail", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                score += 5000000u;
                            }
                            if (score > bestScore)
                            {
                                bestScore = score;
                                bestMethod = method;
                                bestCompSize = compSize;
                                bestLocalOffset = localOffset;
                            }
                        }

                        pos += 46 + nameLen + extraLen + commentLen;
                    }

                    if (bestScore == 0) return null;

                    fs.Seek(bestLocalOffset, SeekOrigin.Begin);
                    byte[] lh = new byte[30];
                    if (fs.Read(lh, 0, 30) != 30) return null;
                    ushort lhNameLen = BitConverter.ToUInt16(lh, 26);
                    ushort lhExtraLen = BitConverter.ToUInt16(lh, 28);
                    fs.Seek(bestLocalOffset + 30 + lhNameLen + lhExtraLen, SeekOrigin.Begin);

                    byte[] compData = new byte[bestCompSize];
                    int r = 0;
                    while (r < (int)bestCompSize)
                    {
                        int n = fs.Read(compData, r, (int)bestCompSize - r);
                        if (n <= 0) break;
                        r += n;
                    }

                    if (bestMethod == 0) return compData;
                    using (MemoryStream inMs = new MemoryStream(compData))
                    using (DeflateStream ds = new DeflateStream(inMs, CompressionMode.Decompress))
                    using (MemoryStream outMs = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = ds.Read(buf, 0, buf.Length)) > 0) outMs.Write(buf, 0, n);
                        return outMs.ToArray();
                    }
                }
            }
            catch
            {
                return null;
            }
        }
    }

    // ========================================================================
    // 3MF Printable G-Code Validator (Pure ZIP Central Directory Inspection)
    // ========================================================================
    internal static class ThreeMfValidator
    {
        public static bool ContainsPrintableGcode(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 22) return false;

                    // Verify ZIP local file header signature (PK)
                    byte[] magic = new byte[4];
                    if (fs.Read(magic, 0, 4) != 4) return false;
                    if (magic[0] != 0x50 || magic[1] != 0x4B || magic[2] != 0x03 || magic[3] != 0x04)
                        return false;

                    // Locate End of Central Directory (EOCD: PK) near end of file
                    int tailLen = (int)Math.Min(fs.Length, 65557L);
                    byte[] tail = new byte[tailLen];
                    fs.Seek(fs.Length - tailLen, SeekOrigin.Begin);
                    int readTail = fs.Read(tail, 0, tailLen);
                    if (readTail < 22) return false;

                    int eocdPos = -1;
                    for (int i = readTail - 22; i >= 0; i--)
                    {
                        if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                        {
                            eocdPos = i;
                            break;
                        }
                    }
                    if (eocdPos < 0) return false;

                    uint cdSize = BitConverter.ToUInt32(tail, eocdPos + 12);
                    uint cdOffset = BitConverter.ToUInt32(tail, eocdPos + 16);

                    if (cdSize == 0 || (long)cdOffset + (long)cdSize > fs.Length)
                        return false;

                    fs.Seek(cdOffset, SeekOrigin.Begin);
                    byte[] cd = new byte[cdSize];
                    int cdRead = 0;
                    while (cdRead < (int)cdSize)
                    {
                        int n = fs.Read(cd, cdRead, (int)cdSize - cdRead);
                        if (n <= 0) break;
                        cdRead += n;
                    }

                    int pos = 0;
                    while (pos + 46 <= cdRead)
                    {
                        if (cd[pos] != 0x50 || cd[pos + 1] != 0x4B || cd[pos + 2] != 0x01 || cd[pos + 3] != 0x02)
                            break;

                        uint compSize = BitConverter.ToUInt32(cd, pos + 20);
                        uint uncompSize = BitConverter.ToUInt32(cd, pos + 24);
                        ushort nameLen = BitConverter.ToUInt16(cd, pos + 28);
                        ushort extraLen = BitConverter.ToUInt16(cd, pos + 30);
                        ushort commentLen = BitConverter.ToUInt16(cd, pos + 32);

                        if (pos + 46 + nameLen > cdRead) break;

                        string entryName = Encoding.UTF8.GetString(cd, pos + 46, nameLen);
                        if ((uncompSize > 0 || compSize > 0) &&
                            (entryName.EndsWith(".gcode", StringComparison.OrdinalIgnoreCase) ||
                             entryName.EndsWith(".gx", StringComparison.OrdinalIgnoreCase)))
                        {
                            return true;
                        }

                        pos += 46 + nameLen + extraLen + commentLen;
                    }
                }
            }
            catch
            {
                return false;
            }
            return false;
        }
    }

    internal static class Crc32Helper
    {
        private static readonly uint[] Table = CreateTable();

        private static uint[] CreateTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    if ((c & 1) != 0) c = 0xEDB88320u ^ (c >> 1);
                    else c >>= 1;
                }
                table[i] = c;
            }
            return table;
        }

        public static uint Compute(byte[] buffer, int offset, int count)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < count; i++)
            {
                byte b = buffer[offset + i];
                crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            }
            return ~crc;
        }
    }

    internal static class FlashForgeClient
    {
        private const int HttpPort = 8898;
        private const int TcpPort = 8899;
        private const int HttpDetailTimeoutMs = 12000;
        private const int TcpTimeoutMs = 4000;

        static FlashForgeClient()
        {
            ServicePointManager.Expect100Continue = false;
        }

        public static PrinterTelemetry FetchStatus(PrinterConfig printer)
        {
            PrinterTelemetry result = new PrinterTelemetry();
            if (printer == null || string.IsNullOrEmpty(printer.IpAddress))
            {
                result.Status = "offline";
                return result;
            }

            string ip = printer.IpAddress.Trim();
            string serial = (printer.SerialNumber ?? string.Empty).Trim();
            string code = (printer.CheckCode ?? string.Empty).Trim();

            string httpPayload;
            int httpCode;
            if (TryHttpPostDetail(ip, serial, code, out httpCode, out httpPayload))
            {
                DebugStore.Record(printer, "HTTP :8898", httpCode, httpPayload, string.Empty);
                if (ParseHttpDetailJson(httpPayload, result))
                {
                    result.Connected = true;

                    if (!result.NozzleTemp.HasValue)
                    {
                        double nz, nzT, bd, bdT;
                        if (TryQueryLegacyTcpTemps(ip, out nz, out nzT, out bd, out bdT))
                        {
                            result.NozzleTemp = nz;
                            result.NozzleTarget = nzT;
                            if (!result.BedTemp.HasValue && bd >= 0) result.BedTemp = bd;
                            if (!result.BedTarget.HasValue && bdT >= 0) result.BedTarget = bdT;
                        }
                    }
                    return result;
                }
            }

            string tcpRaw;
            if (TryFetchLegacyTcpStatus(ip, result, out tcpRaw))
            {
                DebugStore.Record(printer, "TCP :8899", 200, tcpRaw, string.Empty);
                result.Connected = true;
                return result;
            }

            DebugStore.Record(printer, "HTTP :8898 / TCP :8899", httpCode, httpPayload, "Offline or unreachable");
            result.Connected = false;
            result.Status = "offline";
            return result;
        }

        // Tests connection and credentials (IP, Serial Number, Check Code) when saving a printer
        public static PrinterTestResult TestPrinterConnection(PrinterConfig printer)
        {
            PrinterTestResult res = new PrinterTestResult();
            if (printer == null || string.IsNullOrEmpty(printer.IpAddress))
            {
                res.Ok = false;
                res.ErrorCode = -1;
                res.UserMessage = Strings.MsgInvalidIp;
                return res;
            }

            string ip = printer.IpAddress.Trim();
            string serial = (printer.SerialNumber ?? string.Empty).Trim();
            string code = (printer.CheckCode ?? string.Empty).Trim();

            string httpPayload;
            int httpCode;
            if (TryHttpPostDetail(ip, serial, code, out httpCode, out httpPayload))
            {
                DebugStore.Record(printer, "HTTP :8898 (Test)", httpCode, httpPayload, string.Empty);
                try
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.DeserializeObject(httpPayload) as Dictionary<string, object>;
                    if (root != null)
                    {
                        int? apiCode = GetJsonInt(root, "code");
                        string apiMsg = GetJsonString(root, "message");
                        if (string.IsNullOrEmpty(apiMsg)) apiMsg = GetJsonString(root, "msg");

                        if (apiCode.HasValue && apiCode.Value != 0)
                        {
                            res.Ok = false;
                            res.Transport = "HTTP :8898";
                            res.ErrorCode = apiCode.Value;
                            res.RawMessage = apiMsg;
                            res.UserMessage = Strings.FormatPrinterAuthError(apiCode.Value, apiMsg);
                            return res;
                        }

                        PrinterTelemetry t = new PrinterTelemetry();
                        ParseHttpDetailJson(httpPayload, t);
                        res.Ok = true;
                        res.Transport = "HTTP :8898";
                        res.DetectedName = t.PrinterName;
                        res.UserMessage = Strings.FormatPrinterTestSuccess(t.PrinterName, t.NozzleTemp, t.BedTemp);
                        return res;
                    }
                }
                catch (Exception ex)
                {
                    res.Ok = false;
                    res.Transport = "HTTP :8898";
                    res.ErrorCode = httpCode;
                    res.RawMessage = ex.Message;
                    res.UserMessage = Strings.FormatPrinterParseError(httpCode, ex.Message);
                    return res;
                }
            }
            else if (httpCode > 0)
            {
                DebugStore.Record(printer, "HTTP :8898 (Test)", httpCode, httpPayload, "HTTP " + httpCode);
                res.Ok = false;
                res.Transport = "HTTP :8898";
                res.ErrorCode = httpCode;
                res.RawMessage = httpPayload;
                res.UserMessage = Strings.FormatPrinterHttpError(httpCode);
                return res;
            }

            // Fallback to Legacy TCP :8899
            PrinterTelemetry tcpTel = new PrinterTelemetry();
            string tcpRaw;
            if (TryFetchLegacyTcpStatus(ip, tcpTel, out tcpRaw))
            {
                DebugStore.Record(printer, "TCP :8899 (Test)", 200, tcpRaw, string.Empty);
                res.Ok = true;
                res.Transport = "TCP :8899";
                res.DetectedName = tcpTel.PrinterName;
                res.UserMessage = Strings.FormatPrinterTestSuccess(tcpTel.PrinterName, tcpTel.NozzleTemp, tcpTel.BedTemp);
                return res;
            }

            DebugStore.Record(printer, "HTTP :8898 / TCP :8899 (Test)", httpCode, httpPayload, "Connection failed");
            res.Ok = false;
            res.ErrorCode = 0;
            res.UserMessage = Strings.FormatPrinterOfflineError(ip);
            return res;
        }

        public static byte[] FetchThumbnailFromPrinter(PrinterConfig printer, string fileName)
        {
            if (printer == null || string.IsNullOrEmpty(printer.IpAddress) || string.IsNullOrEmpty(fileName)) return null;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}:{1}/gcodeThumb", printer.IpAddress.Trim(), HttpPort));
                req.Method = "POST";
                req.KeepAlive = false;
                req.Timeout = 12000;
                req.ReadWriteTimeout = 15000;
                req.ContentType = "application/json; charset=UTF-8";
                req.Accept = "application/json";
                req.ServicePoint.Expect100Continue = false;

                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> bodyObj = new Dictionary<string, object>();
                bodyObj["serialNumber"] = (printer.SerialNumber ?? string.Empty).Trim();
                bodyObj["checkCode"] = (printer.CheckCode ?? string.Empty).Trim();
                bodyObj["fileName"] = fileName;
                byte[] bodyBytes = Encoding.UTF8.GetBytes(ser.Serialize(bodyObj));
                req.ContentLength = bodyBytes.Length;

                using (Stream reqStream = req.GetRequestStream()) reqStream.Write(bodyBytes, 0, bodyBytes.Length);

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream respStream = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(respStream, Encoding.UTF8))
                {
                    if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300)
                    {
                        string raw = sr.ReadToEnd();
                        Dictionary<string, object> obj = ser.DeserializeObject(raw) as Dictionary<string, object>;
                        if (obj != null)
                        {
                            string b64 = GetJsonString(obj, "imageData");
                            if (!string.IsNullOrEmpty(b64)) return Convert.FromBase64String(b64);
                        }
                    }
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null) { try { wex.Response.Close(); } catch { } }
            }
            catch { }
            return null;
        }

        public static CommandResult SendControlCommand(PrinterConfig printer, string action)
        {
            CommandResult res = new CommandResult();
            if (printer == null || string.IsNullOrEmpty(printer.IpAddress))
            {
                res.Ok = false;
                res.Message = Strings.MsgNoPrinterSelected;
                return res;
            }

            string ip = printer.IpAddress.Trim();
            string serial = (printer.SerialNumber ?? string.Empty).Trim();
            string checkCode = (printer.CheckCode ?? string.Empty).Trim();

            string httpAction = action.ToLowerInvariant();
            if (httpAction == "resume") httpAction = "continue";
            if (httpAction == "stop") httpAction = "cancel";

            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}:{1}/control", ip, HttpPort));
                req.Method = "POST";
                req.KeepAlive = false;
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                req.ContentType = "application/json; charset=UTF-8";
                req.Accept = "application/json";
                req.ServicePoint.Expect100Continue = false;

                Dictionary<string, object> argsObj = new Dictionary<string, object>();
                argsObj["jobID"] = "";
                argsObj["action"] = httpAction;

                Dictionary<string, object> payloadObj = new Dictionary<string, object>();
                payloadObj["cmd"] = "jobCtl_cmd";
                payloadObj["args"] = argsObj;

                Dictionary<string, object> bodyObj = new Dictionary<string, object>();
                bodyObj["serialNumber"] = serial;
                bodyObj["checkCode"] = checkCode;
                bodyObj["payload"] = payloadObj;

                JavaScriptSerializer ser = new JavaScriptSerializer();
                byte[] bodyBytes = Encoding.UTF8.GetBytes(ser.Serialize(bodyObj));
                req.ContentLength = bodyBytes.Length;

                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(bodyBytes, 0, bodyBytes.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream respStream = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(respStream, Encoding.UTF8))
                {
                    int code = (int)resp.StatusCode;
                    string body = sr.ReadToEnd();
                    if (code >= 200 && code < 300)
                    {
                        res.Ok = true;
                        res.Message = body;
                        return res;
                    }
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null) { try { wex.Response.Close(); } catch { } }
            }
            catch { }

            string gcode = string.Empty;
            if (httpAction == "pause") gcode = "~M25";
            else if (httpAction == "continue") gcode = "~M24";
            else if (httpAction == "cancel") gcode = "~M26";

            if (string.IsNullOrEmpty(gcode))
            {
                res.Ok = false;
                res.Message = "Unknown command";
                return res;
            }

            try
            {
                using (TcpClient client = new TcpClient())
                {
                    if (!ConnectWithTimeout(client, ip, TcpPort, TcpTimeoutMs))
                    {
                        res.Ok = false;
                        res.Message = "Connection timeout";
                        return res;
                    }
                    client.ReceiveTimeout = TcpTimeoutMs;
                    client.SendTimeout = TcpTimeoutMs;

                    using (NetworkStream ns = client.GetStream())
                    using (StreamReader reader = new StreamReader(ns, Encoding.UTF8))
                    {
                        SendTcpCmd(ns, reader, "~M601 S1");
                        string resp = SendTcpCmd(ns, reader, gcode);
                        SendTcpCmd(ns, reader, "~M602");

                        res.Ok = true;
                        res.Message = resp.Trim();
                        return res;
                    }
                }
            }
            catch (Exception ex)
            {
                res.Ok = false;
                res.Message = ex.Message;
                return res;
            }
        }

        private static bool TryHttpPostDetail(string ip, string serial, string checkCode, out int statusCode, out string payload)
        {
            statusCode = 0;
            payload = string.Empty;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}:{1}/detail", ip, HttpPort));
                req.Method = "POST";
                req.KeepAlive = false;
                req.Timeout = HttpDetailTimeoutMs;
                req.ReadWriteTimeout = HttpDetailTimeoutMs;
                req.ContentType = "application/json; charset=UTF-8";
                req.Accept = "application/json";
                req.ServicePoint.Expect100Continue = false;

                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> bodyObj = new Dictionary<string, object>();
                bodyObj["serialNumber"] = serial;
                bodyObj["checkCode"] = checkCode;
                byte[] bodyBytes = Encoding.UTF8.GetBytes(ser.Serialize(bodyObj));
                req.ContentLength = bodyBytes.Length;

                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(bodyBytes, 0, bodyBytes.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream respStream = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(respStream, Encoding.UTF8))
                {
                    statusCode = (int)resp.StatusCode;
                    payload = sr.ReadToEnd();
                    return statusCode >= 200 && statusCode < 300;
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    HttpWebResponse httpResp = wex.Response as HttpWebResponse;
                    if (httpResp != null) statusCode = (int)httpResp.StatusCode;
                    try { wex.Response.Close(); } catch { }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool ParseHttpDetailJson(string json, PrinterTelemetry t)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return false;

                int? rootCode = GetJsonInt(root, "code");
                if (rootCode.HasValue && rootCode.Value != 0)
                {
                    string apiMsg = GetJsonString(root, "message");
                    if (string.IsNullOrEmpty(apiMsg)) apiMsg = GetJsonString(root, "msg");
                    t.Status = "error";
                    t.ErrorMessage = string.Format("API {0}{1}", rootCode.Value, string.IsNullOrEmpty(apiMsg) ? string.Empty : (": " + apiMsg));
                    return true;
                }

                Dictionary<string, object> d = root;
                object detailObj;
                if (root.TryGetValue("detail", out detailObj) && detailObj is Dictionary<string, object>)
                    d = (Dictionary<string, object>)detailObj;

                string name = GetJsonString(d, "name");
                if (string.IsNullOrEmpty(name)) name = GetJsonString(d, "machineName");
                t.PrinterName = name;

                string rawStatus = GetJsonString(d, "status").ToLowerInvariant();
                if (string.IsNullOrEmpty(rawStatus)) rawStatus = GetJsonString(d, "machineStatus").ToLowerInvariant();
                if (string.IsNullOrEmpty(rawStatus)) rawStatus = GetJsonString(d, "printStatus").ToLowerInvariant();

                if (rawStatus.Contains("print") || rawStatus.Contains("build") || rawStatus.Contains("busy") ||
                    rawStatus.Contains("heat") || rawStatus.Contains("calibrat") || rawStatus.Contains("level") ||
                    rawStatus.Contains("work") || rawStatus.Contains("run"))
                {
                    t.Status = "printing";
                }
                else if (rawStatus.Contains("pause")) t.Status = "paused";
                else if (rawStatus.Contains("complet") || rawStatus == "done") t.Status = "completed";
                else if (rawStatus.Contains("err") || rawStatus.Contains("fail")) t.Status = "error";
                else t.Status = "ready";

                string errCode = GetJsonString(d, "errorCode");
                if (string.IsNullOrEmpty(errCode)) errCode = GetJsonString(d, "errCode");
                if (!string.IsNullOrEmpty(errCode) && errCode != "0")
                {
                    t.ErrorMessage = errCode;
                    if (t.Status == "ready") t.Status = "error";
                }

                t.FileName = GetJsonString(d, "printFileName");

                double? prog = GetJsonDouble(d, "printProgress");
                if (prog.HasValue)
                {
                    double p = prog.Value;
                    if (p <= 1.0 && p >= 0.0) p *= 100.0;
                    if (p < 0.0) p = 0.0;
                    if (p > 100.0) p = 100.0;
                    t.ProgressPercent = p;
                }

                t.RemainingSeconds = GetJsonInt(d, "estimatedTime");
                t.DurationSeconds = GetJsonInt(d, "printDuration");

                double? w = GetJsonDouble(d, "estimatedRightWeight");
                if (!w.HasValue || w.Value <= 0) w = GetJsonDouble(d, "estimatedLeftWeight");
                if (w.HasValue && w.Value > 0) t.WeightGrams = w.Value;

                t.CurrentLayer = GetJsonInt(d, "printLayer");
                t.TotalLayers = GetJsonInt(d, "targetPrintLayer");

                t.NozzleTemp = GetJsonDoubleFirst(d, "rightTemp", "nozzleTemp", "leftTemp", "extruderTemp");
                t.NozzleTarget = GetJsonDoubleFirst(d, "rightTargetTemp", "nozzleTargetTemp", "leftTargetTemp", "extruderTargetTemp");
                t.BedTemp = GetJsonDoubleFirst(d, "platTemp", "bedTemp");
                t.BedTarget = GetJsonDoubleFirst(d, "platTargetTemp", "bedTargetTemp");

                string camUrl = GetJsonString(d, "cameraStreamUrl");
                if (string.IsNullOrEmpty(camUrl)) camUrl = GetJsonString(d, "cameraUrl");
                t.CameraStreamUrl = camUrl;

                if (t.Status == "ready" && !string.IsNullOrEmpty(t.FileName))
                {
                    bool hasActiveProgress = (t.ProgressPercent.HasValue && t.ProgressPercent.Value > 0.0 && t.ProgressPercent.Value < 100.0);
                    bool hasActiveLayer = (t.CurrentLayer.HasValue && t.CurrentLayer.Value > 0 && t.TotalLayers.HasValue && t.CurrentLayer.Value < t.TotalLayers.Value);
                    bool hasRemaining = (t.RemainingSeconds.HasValue && t.RemainingSeconds.Value > 0);
                    if (hasActiveProgress || hasActiveLayer || hasRemaining)
                    {
                        t.Status = "printing";
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string GetJsonString(Dictionary<string, object> d, string key)
        {
            object val;
            if (d.TryGetValue(key, out val) && val != null) return val.ToString().Trim();
            return string.Empty;
        }

        private static double? GetJsonDouble(Dictionary<string, object> d, string key)
        {
            object val;
            if (d.TryGetValue(key, out val) && val != null)
            {
                double parsed;
                if (double.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                    return parsed;
            }
            return null;
        }

        private static double? GetJsonDoubleFirst(Dictionary<string, object> d, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                double? v = GetJsonDouble(d, keys[i]);
                if (v.HasValue) return v;
            }
            return null;
        }

        private static int? GetJsonInt(Dictionary<string, object> d, string key)
        {
            double? v = GetJsonDouble(d, key);
            if (v.HasValue) return (int)Math.Round(v.Value);
            return null;
        }

        private static bool TryQueryLegacyTcpTemps(string ip, out double nz, out double nzT, out double bd, out double bdT)
        {
            nz = 0; nzT = 0; bd = -1; bdT = -1;
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    if (!ConnectWithTimeout(client, ip, TcpPort, TcpTimeoutMs)) return false;
                    client.ReceiveTimeout = TcpTimeoutMs;
                    client.SendTimeout = TcpTimeoutMs;

                    using (NetworkStream ns = client.GetStream())
                    using (StreamReader reader = new StreamReader(ns, Encoding.UTF8))
                    {
                        SendTcpCmd(ns, reader, "~M601 S1");
                        string m105 = SendTcpCmd(ns, reader, "~M105");
                        SendTcpCmd(ns, reader, "~M602");

                        Match t0 = Regex.Match(m105, @"T0:(\d+\.?\d*)\s*/(\d+\.?\d*)");
                        Match bm = Regex.Match(m105, @"B:(\d+\.?\d*)\s*/(\d+\.?\d*)");
                        if (t0.Success)
                        {
                            double.TryParse(t0.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out nz);
                            double.TryParse(t0.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out nzT);
                            if (bm.Success)
                            {
                                double.TryParse(bm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out bd);
                                double.TryParse(bm.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out bdT);
                            }
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool TryFetchLegacyTcpStatus(string ip, PrinterTelemetry t, out string rawLog)
        {
            rawLog = string.Empty;
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    if (!ConnectWithTimeout(client, ip, TcpPort, TcpTimeoutMs)) return false;
                    client.ReceiveTimeout = TcpTimeoutMs;
                    client.SendTimeout = TcpTimeoutMs;

                    using (NetworkStream ns = client.GetStream())
                    using (StreamReader reader = new StreamReader(ns, Encoding.UTF8))
                    {
                        SendTcpCmd(ns, reader, "~M601 S1");
                        string m115 = SendTcpCmd(ns, reader, "~M115");
                        string m105 = SendTcpCmd(ns, reader, "~M105");
                        string m27 = SendTcpCmd(ns, reader, "~M27");
                        string m119 = SendTcpCmd(ns, reader, "~M119");
                        SendTcpCmd(ns, reader, "~M602");

                        Match mn = Regex.Match(m115, @"Machine Name:\s*(.+)");
                        if (mn.Success) t.PrinterName = mn.Groups[1].Value.Trim();
                        else
                        {
                            Match mt = Regex.Match(m115, @"Machine Type:\s*(.+)");
                            if (mt.Success) t.PrinterName = mt.Groups[1].Value.Trim();
                        }

                        Match t0 = Regex.Match(m105, @"T0:(\d+\.?\d*)\s*/(\d+\.?\d*)");
                        if (t0.Success)
                        {
                            double v1, v2;
                            if (double.TryParse(t0.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v1)) t.NozzleTemp = v1;
                            if (double.TryParse(t0.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v2)) t.NozzleTarget = v2;
                        }

                        Match bm = Regex.Match(m105, @"B:(\d+\.?\d*)\s*/(\d+\.?\d*)");
                        if (bm.Success)
                        {
                            double v1, v2;
                            if (double.TryParse(bm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v1)) t.BedTemp = v1;
                            if (double.TryParse(bm.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v2)) t.BedTarget = v2;
                        }

                        Match sd = Regex.Match(m27, @"SD printing byte\s*(\d+)/(\d+)");
                        if (sd.Success)
                        {
                            double cur, tot;
                            if (double.TryParse(sd.Groups[1].Value, out cur) && double.TryParse(sd.Groups[2].Value, out tot) && tot > 0)
                                t.ProgressPercent = (cur / tot) * 100.0;
                        }

                        Match ly = Regex.Match(m27, @"Layer:\s*(\d+)/(\d+)");
                        if (ly.Success)
                        {
                            int l1, l2;
                            if (int.TryParse(ly.Groups[1].Value, out l1)) t.CurrentLayer = l1;
                            if (int.TryParse(ly.Groups[2].Value, out l2)) t.TotalLayers = l2;
                        }

                        rawLog = "M115:\n" + m115 + "\nM105:\n" + m105 + "\nM27:\n" + m27 + "\nM119:\n" + m119;

                        if (m119.IndexOf("BUILDING", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            m119.IndexOf("PRINTING", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            m119.IndexOf("HEATING", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            m119.IndexOf("BUSY", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            t.Status = "printing";
                        }
                        else if (m119.IndexOf("PAUSED", StringComparison.OrdinalIgnoreCase) >= 0) t.Status = "paused";
                        else if (m119.IndexOf("COMPLETED", StringComparison.OrdinalIgnoreCase) >= 0) t.Status = "completed";
                        else t.Status = "ready";

                        Match cf = Regex.Match(m119, @"CurrentFile:\s*(.+)");
                        if (cf.Success) t.FileName = cf.Groups[1].Value.Trim();

                        if (t.Status == "ready" && !string.IsNullOrEmpty(t.FileName) &&
                            ((t.ProgressPercent.HasValue && t.ProgressPercent.Value > 0.0 && t.ProgressPercent.Value < 100.0) ||
                             (t.CurrentLayer.HasValue && t.CurrentLayer.Value > 0)))
                        {
                            t.Status = "printing";
                        }

                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public static CommandResult UploadFile(
            PrinterConfig printer,
            string filePath,
            bool printNow,
            bool levelingBeforePrint,
            Action<int> onProgress)
        {
            CommandResult res = new CommandResult();
            if (printer == null || string.IsNullOrEmpty(printer.IpAddress))
            {
                res.Ok = false;
                res.Message = Strings.MsgNoPrinterSelected;
                return res;
            }

            if (!File.Exists(filePath))
            {
                res.Ok = false;
                res.Message = Strings.MsgInvalidFile;
                return res;
            }

            FileInfo fi = new FileInfo(filePath);
            if (fi.Length <= 0)
            {
                res.Ok = false;
                res.Message = Strings.MsgEmptyFile;
                return res;
            }

            string ip = printer.IpAddress.Trim();
            string serial = (printer.SerialNumber ?? string.Empty).Trim();
            string code = (printer.CheckCode ?? string.Empty).Trim();
            string safeName = SanitizeFileName(fi.Name);

            if (onProgress != null) onProgress(5);
            int httpCode;
            string httpMsg;
            if (TryUploadHttp8898(ip, serial, code, filePath, safeName, fi.Length, printNow, levelingBeforePrint, onProgress, out httpCode, out httpMsg))
            {
                res.Ok = true;
                res.Message = httpMsg;
                return res;
            }

            if (httpCode == 0 || httpCode == 404 || httpCode == 405)
            {
                if (onProgress != null) onProgress(5);
                string tcpMsg;
                if (TryUploadLegacyTcp8899(ip, filePath, safeName, fi.Length, printNow, onProgress, out tcpMsg))
                {
                    res.Ok = true;
                    res.Message = tcpMsg;
                    return res;
                }

                res.Ok = false;
                res.Message = tcpMsg;
                return res;
            }

            res.Ok = false;
            res.Message = httpMsg;
            return res;
        }

        private static string SanitizeFileName(string raw)
        {
            string cleaned = Regex.Replace(raw.Trim(), @"[^A-Za-z0-9._\- ]", "_");
            return string.IsNullOrEmpty(cleaned) ? "model.gcode" : cleaned;
        }

        private static bool TryUploadHttp8898(
            string ip, string serial, string checkCode, string filePath, string safeName, long fileSize,
            bool printNow, bool levelingBeforePrint, Action<int> onProgress, out int statusCode, out string message)
        {
            statusCode = 0;
            message = string.Empty;
            try
            {
                string boundary = "----FlashDecompilerBoundary" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                byte[] partHead = Encoding.UTF8.GetBytes(
                    "--" + boundary + "\r\n" +
                    "Content-Disposition: form-data; name=\"gcodeFile\"; filename=\"" + safeName + "\"\r\n" +
                    "Content-Type: application/octet-stream\r\n\r\n");
                byte[] partTail = Encoding.UTF8.GetBytes("\r\n--" + boundary + "--\r\n");
                long totalLength = partHead.Length + fileSize + partTail.Length;

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}:{1}/uploadGcode", ip, HttpPort));
                req.Method = "POST";
                req.KeepAlive = false;
                req.Timeout = 120000;
                req.ReadWriteTimeout = 120000;
                req.AllowWriteStreamBuffering = false;
                req.SendChunked = false;
                req.ServicePoint.Expect100Continue = false;
                req.ContentLength = totalLength;
                req.ContentType = "multipart/form-data; boundary=" + boundary;
                req.Accept = "application/json";

                req.Headers.Add("serialNumber", serial);
                req.Headers.Add("checkCode", checkCode);
                req.Headers.Add("fileSize", fileSize.ToString(CultureInfo.InvariantCulture));
                req.Headers.Add("printNow", printNow ? "true" : "false");
                req.Headers.Add("levelingBeforePrint", levelingBeforePrint ? "true" : "false");
                req.Headers.Add("flowCalibration", "false");
                req.Headers.Add("useMatlStation", "false");
                req.Headers.Add("gcodeToolCnt", "0");
                req.Headers.Add("materialMappings", "[]");
                req.Headers.Add("firstLayerInspection", "false");
                req.Headers.Add("timeLapseVideo", "false");

                using (Stream reqStream = req.GetRequestStream())
                using (FileStream fis = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 16384))
                {
                    reqStream.Write(partHead, 0, partHead.Length);
                    byte[] buf = new byte[16384];
                    long sent = 0;
                    int lastPct = 5;
                    int n;
                    while ((n = fis.Read(buf, 0, buf.Length)) > 0)
                    {
                        reqStream.Write(buf, 0, n);
                        sent += n;
                        int pct = (int)(5 + (sent * 90) / fileSize);
                        if (pct > 95) pct = 95;
                        if (pct >= lastPct + 2)
                        {
                            lastPct = pct;
                            if (onProgress != null) onProgress(pct);
                        }
                    }
                    reqStream.Write(partTail, 0, partTail.Length);
                    reqStream.Flush();
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream respStream = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(respStream, Encoding.UTF8))
                {
                    statusCode = (int)resp.StatusCode;
                    string body = sr.ReadToEnd();

                    bool jsonOk = true;
                    try
                    {
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> js = ser.DeserializeObject(body) as Dictionary<string, object>;
                        if (js != null && js.ContainsKey("code"))
                        {
                            int? codeVal = GetJsonInt(js, "code");
                            if (codeVal.HasValue && codeVal.Value != 0) jsonOk = false;
                        }
                    }
                    catch { }

                    bool ok = (statusCode >= 200 && statusCode < 300) && jsonOk;
                    if (ok && onProgress != null) onProgress(100);
                    message = string.IsNullOrEmpty(body) ? ("HTTP " + statusCode) : body;
                    return ok;
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    HttpWebResponse httpResp = wex.Response as HttpWebResponse;
                    if (httpResp != null) statusCode = (int)httpResp.StatusCode;
                    try { wex.Response.Close(); } catch { }
                }
                message = wex.Message;
                return false;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        private static bool TryUploadLegacyTcp8899(
            string ip, string filePath, string safeName, long fileSize, bool printNow, Action<int> onProgress, out string message)
        {
            message = string.Empty;
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    if (!ConnectWithTimeout(client, ip, TcpPort, 6000))
                    {
                        message = "Connection timeout";
                        return false;
                    }
                    client.ReceiveTimeout = 15000;
                    client.SendTimeout = 15000;

                    using (NetworkStream ns = client.GetStream())
                    using (StreamReader reader = new StreamReader(ns, Encoding.UTF8))
                    {
                        SendTcpCmd(ns, reader, "~M601 S1");

                        string m28 = SendTcpCmd(ns, reader, string.Format("~M28 {0} 0:/user/{1}", fileSize, safeName));
                        if (m28.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            SendTcpCmd(ns, reader, "~M602");
                            message = m28.Trim();
                            return false;
                        }

                        using (FileStream fis = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096))
                        {
                            byte[] chunkBuf = new byte[4096];
                            byte[] packetBuf = new byte[16 + 4096];
                            uint packetCounter = 0;
                            long sent = 0;
                            int lastPct = 5;

                            while (true)
                            {
                                int readTotal = 0;
                                while (readTotal < 4096)
                                {
                                    int n = fis.Read(chunkBuf, readTotal, 4096 - readTotal);
                                    if (n <= 0) break;
                                    readTotal += n;
                                }
                                if (readTotal <= 0) break;

                                uint crc = Crc32Helper.Compute(chunkBuf, 0, readTotal);

                                packetBuf[0] = 0x5A;
                                packetBuf[1] = 0x5A;
                                packetBuf[2] = 0xA5;
                                packetBuf[3] = 0xA5;
                                WriteUInt32BE(packetBuf, 4, packetCounter);
                                WriteUInt32BE(packetBuf, 8, (uint)readTotal);
                                WriteUInt32BE(packetBuf, 12, crc);

                                Buffer.BlockCopy(chunkBuf, 0, packetBuf, 16, readTotal);
                                if (readTotal < 4096) Array.Clear(packetBuf, 16 + readTotal, 4096 - readTotal);

                                ns.Write(packetBuf, 0, packetBuf.Length);
                                ns.Flush();

                                string ack = ReadTcpResponse(reader);
                                if (ack.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    SendTcpCmd(ns, reader, "~M29");
                                    SendTcpCmd(ns, reader, "~M602");
                                    message = string.Format("Packet #{0} failed", packetCounter);
                                    return false;
                                }

                                packetCounter++;
                                sent += readTotal;
                                int pct = (int)(5 + (sent * 85) / fileSize);
                                if (pct > 90) pct = 90;
                                if (pct >= lastPct + 3)
                                {
                                    lastPct = pct;
                                    if (onProgress != null) onProgress(pct);
                                }
                            }
                        }

                        SendTcpCmd(ns, reader, "~M29");
                        if (onProgress != null) onProgress(93);
                        SendTcpCmd(ns, reader, "~M661");

                        if (printNow)
                        {
                            if (onProgress != null) onProgress(97);
                            SendTcpCmd(ns, reader, string.Format("~M23 0:/user/{0}", safeName));
                            SendTcpCmd(ns, reader, "~M24");
                        }

                        SendTcpCmd(ns, reader, "~M602");
                        if (onProgress != null) onProgress(100);
                        message = "OK";
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        private static void WriteUInt32BE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)((val >> 24) & 0xFF);
            buf[offset + 1] = (byte)((val >> 16) & 0xFF);
            buf[offset + 2] = (byte)((val >> 8) & 0xFF);
            buf[offset + 3] = (byte)(val & 0xFF);
        }

        private static bool ConnectWithTimeout(TcpClient client, string ip, int port, int timeoutMs)
        {
            IAsyncResult ar = client.BeginConnect(ip, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false))
            {
                try { client.Close(); } catch { }
                return false;
            }
            client.EndConnect(ar);
            return true;
        }

        private static string SendTcpCmd(NetworkStream ns, StreamReader reader, string cmd)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(cmd + "\r\n");
            ns.Write(bytes, 0, bytes.Length);
            ns.Flush();
            return ReadTcpResponse(reader);
        }

        private static string ReadTcpResponse(StreamReader reader)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 30; i++)
            {
                string line = reader.ReadLine();
                if (line == null) break;
                sb.AppendLine(line);
                if (line.Trim().Equals("ok", StringComparison.OrdinalIgnoreCase)) break;
            }
            return sb.ToString();
        }
    }

    // ========================================================================
    // Custom Crisp Rectangular Controls (Theme-Aware & Keyboard Accessible)
    // ========================================================================
    internal class CardPanel : Panel
    {
        public CardPanel()
        {
            this.DoubleBuffered = true;
            this.BackColor = AppTheme.CardBg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle rect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
            using (SolidBrush fill = new SolidBrush(AppTheme.CardBg))
            using (Pen border = new Pen(AppTheme.CardBorder, 1f))
            {
                e.Graphics.FillRectangle(fill, this.ClientRectangle);
                e.Graphics.DrawRectangle(border, rect);
            }
        }
    }

    internal class SlimProgressBar : Control
    {
        private double progressRatio;
        public Color FillColor;

        public double ProgressRatio
        {
            get { return progressRatio; }
            set
            {
                double v = value;
                if (v < 0.0) v = 0.0;
                if (v > 1.0) v = 1.0;
                progressRatio = v;
                this.Invalidate();
            }
        }

        public SlimProgressBar()
        {
            FillColor = AppTheme.AccentBlue;
            this.DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush trackBrush = new SolidBrush(AppTheme.TrackBg))
            {
                e.Graphics.FillRectangle(trackBrush, this.ClientRectangle);
            }

            if (progressRatio > 0.001)
            {
                int fillW = (int)Math.Round(this.Width * progressRatio);
                if (fillW < 2) fillW = 2;
                if (fillW > this.Width) fillW = this.Width;
                using (SolidBrush fillBrush = new SolidBrush(FillColor))
                {
                    e.Graphics.FillRectangle(fillBrush, 0, 0, fillW, this.Height);
                }
            }
        }
    }

    internal class FlatRectButton : Button
    {
        public bool DrawBorder;

        public FlatRectButton()
        {
            DrawBorder = false;
            this.FlatStyle = FlatStyle.Flat;
            this.FlatAppearance.BorderSize = 0;
            this.DoubleBuffered = true;
            this.Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Rectangle rect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
            Color fillCol = this.Enabled ? this.BackColor : AppTheme.DisabledBtnBg;
            Color textCol = this.Enabled ? this.ForeColor : AppTheme.DisabledBtnText;

            using (SolidBrush fill = new SolidBrush(fillCol))
            {
                pevent.Graphics.FillRectangle(fill, this.ClientRectangle);
            }

            if (DrawBorder || this.Focused)
            {
                Color bCol = this.Focused ? AppTheme.AccentBlue : AppTheme.CardBorder;
                using (Pen pen = new Pen(bCol, this.Focused ? 1.5f : 1f))
                {
                    pevent.Graphics.DrawRectangle(pen, rect);
                }
            }

            TextRenderer.DrawText(
                pevent.Graphics,
                this.Text,
                this.Font,
                this.ClientRectangle,
                textCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    internal class ThemedDropdown : Control
    {
        private List<string> items = new List<string>();
        private int selectedIndex = -1;
        private ContextMenuStrip menu;

        public event EventHandler SelectedIndexChanged;

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                if (value >= -1 && value < items.Count && selectedIndex != value)
                {
                    selectedIndex = value;
                    this.Invalidate();
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                }
            }
        }

        public ThemedDropdown()
        {
            this.DoubleBuffered = true;
            this.Cursor = Cursors.Hand;
            this.TabStop = true;
            this.SetStyle(ControlStyles.Selectable, true);
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.AccessibleRole = AccessibleRole.ComboBox;
            menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.Renderer = new ThemedMenuRenderer();
        }

        public void SetItems(IEnumerable<string> newItems, int newSelectedIndex)
        {
            items.Clear();
            foreach (string s in newItems) items.Add(s);
            if (newSelectedIndex >= 0 && newSelectedIndex < items.Count) selectedIndex = newSelectedIndex;
            else if (items.Count > 0) selectedIndex = 0;
            else selectedIndex = -1;
            this.Invalidate();
        }

        public void RefreshMenuTheme()
        {
            menu.Renderer = new ThemedMenuRenderer();
            menu.BackColor = AppTheme.SurfaceBg;
            menu.ForeColor = AppTheme.TextPrimary;
            this.Invalidate();
        }

        private void OpenDropdownMenu()
        {
            if (items.Count == 0) return;

            menu.Items.Clear();
            menu.Renderer = new ThemedMenuRenderer();
            menu.BackColor = AppTheme.SurfaceBg;
            menu.ForeColor = AppTheme.TextPrimary;

            for (int i = 0; i < items.Count; i++)
            {
                int capturedIdx = i;
                ToolStripMenuItem mi = new ToolStripMenuItem(items[i]);
                mi.BackColor = AppTheme.SurfaceBg;
                mi.ForeColor = AppTheme.TextPrimary;
                mi.Font = (i == selectedIndex) ? new Font(this.Font, FontStyle.Bold) : this.Font;
                mi.Click += delegate { SelectedIndex = capturedIdx; };
                menu.Items.Add(mi);
            }

            menu.MinimumSize = new Size(this.Width, 0);
            menu.Show(this, new Point(0, this.Height));
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            this.Focus();
            OpenDropdownMenu();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || e.KeyCode == Keys.Down)
            {
                OpenDropdownMenu();
                e.Handled = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); this.Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); this.Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle rect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
            Color borderCol = this.Focused ? AppTheme.AccentBlue : AppTheme.CardBorder;
            using (SolidBrush bg = new SolidBrush(AppTheme.InputBg))
            using (Pen border = new Pen(borderCol, this.Focused ? 1.5f : 1f))
            {
                e.Graphics.FillRectangle(bg, this.ClientRectangle);
                e.Graphics.DrawRectangle(border, rect);
            }

            string text = (selectedIndex >= 0 && selectedIndex < items.Count) ? items[selectedIndex] : string.Empty;
            Rectangle textRect = new Rectangle(8, 0, Math.Max(10, this.Width - 28), this.Height);
            TextRenderer.DrawText(
                e.Graphics,
                text,
                this.Font,
                textRect,
                AppTheme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            int cx = this.Width - 14;
            int cy = this.Height / 2;
            Point[] arrow = new Point[]
            {
                new Point(cx - 4, cy - 2),
                new Point(cx + 4, cy - 2),
                new Point(cx, cy + 3)
            };
            using (SolidBrush arrowBrush = new SolidBrush(AppTheme.TextMuted))
            {
                e.Graphics.FillPolygon(arrowBrush, arrow);
            }
        }
    }

    // ========================================================================
    // Core Program & G-Code Converter Engine
    // ========================================================================
    static class Program
    {
        private const decimal BedHalfSize = 110.0m;
        private const double ArcSegmentLengthMm = 0.35;
        private static readonly bool OverwriteOriginal = true;

        public static bool IsRussian =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

        private static readonly Regex M83Regex = new Regex(@"^(\s*)M83(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex M82Regex = new Regex(@"^\s*M82(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G17Regex = new Regex(@"^\s*G17(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G92Regex = new Regex(@"^\s*G92(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G01Regex = new Regex(@"^\s*G0?[01](?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G23Regex = new Regex(@"^\s*G0?([23])(?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GMoveAnyRegex = new Regex(@"^\s*G0?[0-3](?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex XYCoordRegex = new Regex(@"(?<![A-Za-z])([XY])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EParamRegex = new Regex(@"(?<![A-Za-z])([E])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ParamRegex = new Regex(@"(?<![A-Za-z])([XYZIJREF])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LeadingDotRegex = new Regex(@"(?<![A-Za-z])([XYZIJRF])([+-]?)(\.\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            AppSettings initialSettings = AppSettings.Load();
            AppTheme.ApplyMode(initialSettings.ThemeMode);
            IsRussian = initialSettings.ResolveIsRussian();

            if (args != null && args.Length > 0)
            {
                RunSingleFileWithMessageBox(args[0], true);
                return;
            }

            Application.Run(new MainForm());
        }

        public static void RunSingleFileWithMessageBox(string filePath, bool playSound)
        {
            if (string.IsNullOrEmpty(filePath) ||
                !File.Exists(filePath) ||
                !string.Equals(Path.GetExtension(filePath), ".gcode", StringComparison.OrdinalIgnoreCase))
            {
                if (playSound) SystemSounds.Hand.Play();
                MessageBox.Show(Strings.MsgInvalidGcodeOnly, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            try
            {
                AppSettings settings = AppSettings.Load();
                ConversionStats stats = ProcessGCodeFile(filePath, settings);

                if (stats.TotalModifiedLines > 0)
                {
                    if (playSound) SystemSounds.Asterisk.Play();
                    MessageBox.Show(
                        string.Format(Strings.MsgSuccessFormat, stats.PurgeLinesFixed, stats.ExtrusionLinesConverted, stats.ArcsLinearized, stats.TotalModifiedLines),
                        Strings.TitleDone,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                else
                {
                    if (playSound) SystemSounds.Asterisk.Play();
                    MessageBox.Show(Strings.MsgNoChanges, Strings.TitleNoChanges, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception)
            {
                if (playSound) SystemSounds.Hand.Play();
                MessageBox.Show(string.Format(Strings.MsgAccessErrorFormat, Path.GetFileName(filePath)), Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        public static ConversionStats ProcessGCodeFile(string filePath, AppSettings settings)
        {
            string directory = Path.GetDirectoryName(filePath);
            string tempPath = Path.Combine(directory, Path.GetFileName(filePath) + ".tmp_conv_" + Guid.NewGuid().ToString("N"));
            ConversionStats stats = new ConversionStats();

            try
            {
                using (FileStream input = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
                using (FileStream output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                {
                    bool inConfigBlock = false;
                    bool inThumbnailBlock = false;
                    bool inStartupBlock = true;
                    bool isRelativeExtrusion = false;

                    double curX = 0.0, curY = 0.0, curZ = 0.0;
                    decimal curE = 0m;
                    Encoding utf8NoBom = new UTF8Encoding(false);

                    byte[] lineBytes;
                    byte[] eolBytes;

                    while (ReadRawLine(input, out lineBytes, out eolBytes))
                    {
                        string lineText = utf8NoBom.GetString(lineBytes);
                        string trimmed = lineText.TrimStart('\uFEFF').TrimStart();

                        if (trimmed.StartsWith("; CONFIG_BLOCK_START", StringComparison.OrdinalIgnoreCase)) inConfigBlock = true;
                        else if (trimmed.StartsWith("; CONFIG_BLOCK_END", StringComparison.OrdinalIgnoreCase)) inConfigBlock = false;

                        if (trimmed.StartsWith("; THUMBNAIL_BLOCK_START", StringComparison.OrdinalIgnoreCase)) inThumbnailBlock = true;
                        else if (trimmed.StartsWith("; THUMBNAIL_BLOCK_END", StringComparison.OrdinalIgnoreCase)) inThumbnailBlock = false;

                        if (inStartupBlock && !inConfigBlock && !inThumbnailBlock &&
                            (trimmed.StartsWith(";LAYER_CHANGE", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("; filament start gcode", StringComparison.OrdinalIgnoreCase)))
                        {
                            inStartupBlock = false;
                        }

                        if (!inConfigBlock && !inThumbnailBlock && trimmed.Length > 0 && !trimmed.StartsWith(";"))
                        {
                            List<string> replacementLines;
                            bool purgeChanged, extrusionChanged, arcChanged, m83Changed;

                            if (TryConvertLine(
                                lineText, inStartupBlock, settings,
                                ref isRelativeExtrusion, ref curX, ref curY, ref curZ, ref curE,
                                out replacementLines, out purgeChanged, out extrusionChanged, out arcChanged, out m83Changed))
                            {
                                for (int idx = 0; idx < replacementLines.Count; idx++)
                                {
                                    byte[] newBytes = utf8NoBom.GetBytes(replacementLines[idx]);
                                    output.Write(newBytes, 0, newBytes.Length);
                                    if (eolBytes.Length > 0) output.Write(eolBytes, 0, eolBytes.Length);
                                    else if (idx < replacementLines.Count - 1) output.WriteByte((byte)'\n');
                                }

                                if (purgeChanged) stats.PurgeLinesFixed++;
                                if (extrusionChanged) stats.ExtrusionLinesConverted++;
                                if (arcChanged) stats.ArcsLinearized++;
                                if (m83Changed) stats.M83ReplacedCount++;
                                stats.TotalModifiedLines++;
                                continue;
                            }
                        }

                        if (lineBytes.Length > 0) output.Write(lineBytes, 0, lineBytes.Length);
                        if (eolBytes.Length > 0) output.Write(eolBytes, 0, eolBytes.Length);
                    }
                }

                if (stats.TotalModifiedLines > 0)
                {
                    if (OverwriteOriginal) File.Replace(tempPath, filePath, null);
                    else
                    {
                        string fixedName = Path.GetFileNameWithoutExtension(filePath) + "_fixed" + Path.GetExtension(filePath);
                        string fixedPath = Path.Combine(directory, fixedName);
                        if (File.Exists(fixedPath)) File.Delete(fixedPath);
                        File.Move(tempPath, fixedPath);
                    }
                }
                else
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
            }
            catch
            {
                if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { } }
                throw;
            }

            return stats;
        }

        private static bool TryConvertLine(
            string line, bool inStartupBlock, AppSettings settings,
            ref bool isRelativeExtrusion, ref double curX, ref double curY, ref double curZ, ref decimal curE,
            out List<string> outputLines, out bool purgeChanged, out bool extrusionChanged, out bool arcChanged, out bool m83Changed)
        {
            outputLines = null;
            purgeChanged = false;
            extrusionChanged = false;
            arcChanged = false;
            m83Changed = false;

            int commentIndex = line.IndexOf(';');
            string codePart = commentIndex >= 0 ? line.Substring(0, commentIndex) : line;
            string commentPart = commentIndex >= 0 ? line.Substring(commentIndex) : string.Empty;

            if (M83Regex.IsMatch(codePart))
            {
                isRelativeExtrusion = true;
                codePart = M83Regex.Replace(codePart, "$1M82", 1);
                m83Changed = true;
                outputLines = new List<string>(1);
                outputLines.Add(codePart + commentPart);
                return true;
            }

            if (M82Regex.IsMatch(codePart))
            {
                isRelativeExtrusion = false;
                return false;
            }

            if (settings.EnableArcFix && G17Regex.IsMatch(codePart))
            {
                arcChanged = true;
                outputLines = new List<string>(1);
                outputLines.Add("; " + line);
                return true;
            }

            if (G92Regex.IsMatch(codePart))
            {
                foreach (Match pm in ParamRegex.Matches(codePart))
                {
                    string axis = pm.Groups[1].Value.ToUpperInvariant();
                    string valStr = pm.Groups[2].Value;
                    if (axis == "E")
                    {
                        decimal eVal;
                        if (decimal.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out eVal)) curE = eVal;
                    }
                    else
                    {
                        double dVal;
                        if (double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                        {
                            if (axis == "X") curX = dVal;
                            else if (axis == "Y") curY = dVal;
                            else if (axis == "Z") curZ = dVal;
                        }
                    }
                }
                return false;
            }

            Match arcMatch = G23Regex.Match(codePart);
            if (settings.EnableArcFix && arcMatch.Success)
            {
                bool isClockwise = (arcMatch.Groups[1].Value == "2");
                outputLines = LinearizeArcCommand(codePart, commentPart, isClockwise, isRelativeExtrusion, ref curX, ref curY, ref curZ, ref curE, out extrusionChanged);
                arcChanged = true;
                return true;
            }

            if (!GMoveAnyRegex.IsMatch(codePart)) return false;

            bool lineModified = false;

            if (settings.EnablePurgeFix && settings.PurgeShiftMm > 0m && inStartupBlock && G01Regex.IsMatch(codePart))
            {
                decimal shiftAmount = settings.PurgeShiftMm;
                decimal maxAllowed = BedHalfSize - shiftAmount;
                if (maxAllowed < 50.0m) maxAllowed = 50.0m;

                bool localPurgeChanged = false;
                codePart = XYCoordRegex.Replace(codePart, delegate(Match m)
                {
                    string axis = m.Groups[1].Value;
                    string numStr = m.Groups[2].Value;
                    decimal val;
                    if (!decimal.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) return m.Value;
                    if (Math.Abs(val) > maxAllowed)
                    {
                        decimal newVal = val > 0m ? val - shiftAmount : val + shiftAmount;
                        if (val > 0m && newVal > maxAllowed) newVal = maxAllowed;
                        if (val < 0m && newVal < -maxAllowed) newVal = -maxAllowed;
                        localPurgeChanged = true;
                        return axis + newVal.ToString("0.#####", CultureInfo.InvariantCulture);
                    }
                    return m.Value;
                });

                if (localPurgeChanged) { purgeChanged = true; lineModified = true; }
            }

            if (EParamRegex.IsMatch(codePart))
            {
                bool localExtrusionChanged = false;
                bool relMode = isRelativeExtrusion;
                decimal accE = curE;

                codePart = EParamRegex.Replace(codePart, delegate(Match m)
                {
                    string axis = m.Groups[1].Value;
                    string numStr = m.Groups[2].Value;
                    decimal val;
                    if (!decimal.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) return m.Value;

                    if (relMode)
                    {
                        accE += val;
                        string formatted = accE.ToString("0.#####", CultureInfo.InvariantCulture);
                        if (!string.Equals(numStr, formatted, StringComparison.Ordinal)) localExtrusionChanged = true;
                        return axis + formatted;
                    }
                    else
                    {
                        accE = val;
                        if (numStr.StartsWith(".") || numStr.StartsWith("-.") || numStr.StartsWith("+."))
                        {
                            localExtrusionChanged = true;
                            return axis + val.ToString("0.#####", CultureInfo.InvariantCulture);
                        }
                        return m.Value;
                    }
                });

                curE = accE;
                if (localExtrusionChanged) { extrusionChanged = true; lineModified = true; }
            }

            if (LeadingDotRegex.IsMatch(codePart))
            {
                codePart = LeadingDotRegex.Replace(codePart, delegate(Match m)
                {
                    string sign = m.Groups[2].Value;
                    if (sign == "+") sign = string.Empty;
                    return m.Groups[1].Value + sign + "0" + m.Groups[3].Value;
                });
                lineModified = true;
            }

            foreach (Match pm in ParamRegex.Matches(codePart))
            {
                string axis = pm.Groups[1].Value.ToUpperInvariant();
                if (axis == "X" || axis == "Y" || axis == "Z")
                {
                    double dVal;
                    if (double.TryParse(pm.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                    {
                        if (axis == "X") curX = dVal;
                        else if (axis == "Y") curY = dVal;
                        else if (axis == "Z") curZ = dVal;
                    }
                }
            }

            if (lineModified)
            {
                outputLines = new List<string>(1);
                outputLines.Add(codePart + commentPart);
                return true;
            }
            return false;
        }

        private static List<string> LinearizeArcCommand(
            string codePart, string commentPart, bool isClockwise, bool isRelativeExtrusion,
            ref double curX, ref double curY, ref double curZ, ref decimal curE, out bool extrusionChanged)
        {
            extrusionChanged = false;
            List<string> lines = new List<string>();

            bool hasX = false, hasY = false, hasZ = false, hasI = false, hasJ = false, hasR = false, hasE = false, hasF = false;
            double targetX = curX, targetY = curY, targetZ = curZ, iVal = 0.0, jVal = 0.0, rVal = 0.0;
            decimal eParam = 0m;
            string fStr = string.Empty;

            foreach (Match pm in ParamRegex.Matches(codePart))
            {
                string axis = pm.Groups[1].Value.ToUpperInvariant();
                string valStr = pm.Groups[2].Value;
                if (axis == "E")
                {
                    decimal ev;
                    if (decimal.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out ev)) { hasE = true; eParam = ev; }
                }
                else if (axis == "F")
                {
                    hasF = true;
                    if (valStr.StartsWith(".")) valStr = "0" + valStr;
                    fStr = valStr;
                }
                else
                {
                    double dv;
                    if (double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                    {
                        if (axis == "X") { hasX = true; targetX = dv; }
                        else if (axis == "Y") { hasY = true; targetY = dv; }
                        else if (axis == "Z") { hasZ = true; targetZ = dv; }
                        else if (axis == "I") { hasI = true; iVal = dv; }
                        else if (axis == "J") { hasJ = true; jVal = dv; }
                        else if (axis == "R") { hasR = true; rVal = dv; }
                    }
                }
            }

            decimal startE = curE;
            decimal targetE = curE;
            if (hasE)
            {
                if (isRelativeExtrusion) { targetE = startE + eParam; extrusionChanged = true; }
                else targetE = eParam;
            }

            if (!hasX && !hasY && !hasE && hasZ)
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("G1 Z").Append(targetZ.ToString("0.#####", CultureInfo.InvariantCulture));
                if (hasF) sb.Append(" F").Append(fStr);
                sb.Append(commentPart);
                lines.Add(sb.ToString());
                curZ = targetZ;
                return lines;
            }

            if (!hasI && !hasJ && hasR && Math.Abs(rVal) > 1e-6)
            {
                double dx = targetX - curX, dy = targetY - curY;
                double d2 = dx * dx + dy * dy, d = Math.Sqrt(d2);
                if (d > 1e-6)
                {
                    double h2 = rVal * rVal - (d2 * 0.25);
                    if (h2 < 0.0) h2 = 0.0;
                    double h = Math.Sqrt(h2);
                    double sign = (isClockwise ? -1.0 : 1.0) * (rVal < 0.0 ? -1.0 : 1.0);
                    iVal = dx * 0.5 - (dy * h / d) * sign;
                    jVal = dy * 0.5 + (dx * h / d) * sign;
                    hasI = true; hasJ = true;
                }
            }

            double startRadius = Math.Sqrt(iVal * iVal + jVal * jVal);
            double chordLength = Math.Sqrt((targetX - curX) * (targetX - curX) + (targetY - curY) * (targetY - curY));

            if ((!hasI && !hasJ) || startRadius < 1e-5 || (chordLength > 1e-5 && startRadius > 500.0 && chordLength < 1.5))
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("G1");
                if (hasX) sb.Append(" X").Append(targetX.ToString("0.###", CultureInfo.InvariantCulture));
                if (hasY) sb.Append(" Y").Append(targetY.ToString("0.###", CultureInfo.InvariantCulture));
                if (hasZ) sb.Append(" Z").Append(targetZ.ToString("0.#####", CultureInfo.InvariantCulture));
                if (hasE) sb.Append(" E").Append(targetE.ToString("0.#####", CultureInfo.InvariantCulture));
                if (hasF) sb.Append(" F").Append(fStr);
                sb.Append(commentPart);
                lines.Add(sb.ToString());
                curX = targetX; curY = targetY; curZ = targetZ; curE = targetE;
                return lines;
            }

            double cx = curX + iVal, cy = curY + jVal;
            double endRadius = Math.Sqrt((targetX - cx) * (targetX - cx) + (targetY - cy) * (targetY - cy));
            double startAngle = Math.Atan2(curY - cy, curX - cx);
            double endAngle = Math.Atan2(targetY - cy, targetX - cx);
            double sweep = endAngle - startAngle;

            bool isFullCircle = (chordLength < 1e-4);
            const double angleEps = 1e-7;

            if (isFullCircle) sweep = isClockwise ? (-2.0 * Math.PI) : (2.0 * Math.PI);
            else if (isClockwise)
            {
                if (sweep > angleEps) sweep -= 2.0 * Math.PI;
                else if (sweep > 0.0) sweep = 0.0;
            }
            else
            {
                if (sweep < -angleEps) sweep += 2.0 * Math.PI;
                else if (sweep < 0.0) sweep = 0.0;
            }

            double arcLength = 0.5 * (startRadius + endRadius) * Math.Abs(sweep);
            int steps = (int)Math.Ceiling(arcLength / ArcSegmentLengthMm);
            if (steps < 1) steps = 1;
            if (steps > 2000) steps = 2000;

            double startZ = curZ;
            decimal deltaE = targetE - startE;

            for (int k = 1; k <= steps; k++)
            {
                double t = (double)k / (double)steps;
                double xk, yk, zk;
                decimal ek;

                if (k == steps) { xk = targetX; yk = targetY; zk = targetZ; ek = targetE; }
                else
                {
                    double angle = startAngle + sweep * t;
                    double rk = startRadius + (endRadius - startRadius) * t;
                    xk = cx + rk * Math.Cos(angle);
                    yk = cy + rk * Math.Sin(angle);
                    zk = startZ + (targetZ - startZ) * t;
                    ek = startE + (deltaE * (decimal)k) / (decimal)steps;
                }

                StringBuilder sb = new StringBuilder(64);
                sb.Append("G1 X").Append(xk.ToString("0.###", CultureInfo.InvariantCulture))
                  .Append(" Y").Append(yk.ToString("0.###", CultureInfo.InvariantCulture));
                if (hasZ) sb.Append(" Z").Append(zk.ToString("0.#####", CultureInfo.InvariantCulture));
                if (hasE) sb.Append(" E").Append(ek.ToString("0.#####", CultureInfo.InvariantCulture));
                if (k == 1 && hasF) sb.Append(" F").Append(fStr);
                if (k == steps && commentPart.Length > 0) sb.Append(commentPart);
                lines.Add(sb.ToString());
            }

            curX = targetX; curY = targetY; curZ = targetZ; curE = targetE;
            return lines;
        }

        private static bool ReadRawLine(Stream stream, out byte[] lineBytes, out byte[] eolBytes)
        {
            List<byte> buffer = new List<byte>(128);
            int b = stream.ReadByte();
            if (b == -1) { lineBytes = new byte[0]; eolBytes = new byte[0]; return false; }

            while (b != -1)
            {
                if (b == '\r')
                {
                    int next = stream.ReadByte();
                    if (next == '\n') { lineBytes = buffer.ToArray(); eolBytes = new byte[] { (byte)'\r', (byte)'\n' }; return true; }
                    if (next != -1) stream.Position -= 1;
                    lineBytes = buffer.ToArray(); eolBytes = new byte[] { (byte)'\r' }; return true;
                }
                else if (b == '\n')
                {
                    lineBytes = buffer.ToArray(); eolBytes = new byte[] { (byte)'\n' }; return true;
                }
                buffer.Add((byte)b);
                b = stream.ReadByte();
            }
            lineBytes = buffer.ToArray(); eolBytes = new byte[0]; return true;
        }
    }

    // ========================================================================
    // Main GUI Window (Accessible, Compact, Crisp Rectangular, Theme-Aware)
    // ========================================================================
    internal class MainForm : Form
    {
        private MenuStrip menuStrip;
        private ToolStripMenuItem languageMenuItem;
        private ToolStripMenuItem langEnItem;
        private ToolStripMenuItem langRuItem;
        private ToolStripMenuItem printersMenuItem;
        private ToolStripMenuItem settingsMenuItem;
        private ToolStripMenuItem helpMenuItem;

        private Panel scrollContainer;
        private ToolTip mainTip;

        // Top printer bar
        private CardPanel printerBar;
        private Panel statusDotPanel;
        private Color statusDotColor = AppTheme.AccentRed;
        private ThemedDropdown ddPrinters;
        private Label lblPrinterIp;
        private Label lblNoPrintersPrompt;
        private FlatRectButton btnTopAction;

        // Drop zone & action buttons
        private Panel dropPanel;
        private Label dropLabel;
        private FlatRectButton convertButton;
        private FlatRectButton previewButton;
        private FlatRectButton cameraButton;
        private FlatRectButton printButton;
        private byte[] localThumbnailBytes;
        private CheckBox chkPrintNow;
        private CheckBox chkLeveling;
        private SlimProgressBar uploadProgressBar;
        private Label lblUploadStatus;

        // Compact Telemetry Cards
        private CardPanel cardStatus;
        private Label lblCardStatusLine;
        private Label lblCardFileName;
        private SlimProgressBar barPrintProgress;
        private Label lblCardPercent;
        private Label lblCardWeight;

        private CardPanel cardRem;
        private Label lblCardRemTop;
        private Label lblCardRemEta;

        private CardPanel cardLayer;
        private Label lblCardLayerTop;
        private Label lblCardLayerDur;

        private CardPanel cardNozzle;
        private Label lblCardNozzleTitle;
        private Label lblCardNozzleVal;
        private SlimProgressBar barNozzle;

        private CardPanel cardBed;
        private Label lblCardBedTitle;
        private Label lblCardBedVal;
        private SlimProgressBar barBed;

        private FlatRectButton btnPause;
        private FlatRectButton btnStop;

        private PrinterStoreData printerStore;
        private PrinterTelemetry lastTelemetry;
        private string selectedFilePath;
        private bool isDragHover;
        private bool isUploading;
        private bool isSendingCommand;
        private int isPollingFlag;
        private System.Windows.Forms.Timer pollTimer;
        private System.Windows.Forms.Timer statusClearTimer;

        public MainForm()
        {
            printerStore = PrinterStorage.Load();
            lastTelemetry = new PrinterTelemetry();
            InitializeUI();
            TryApplySystemPrinterIcon();
            ApplyThemeColors();
            ApplyLanguage();
            ReloadPrinterDropdown();
            StartPollingTimer();
            TriggerPollNow();
            CheckAutoUpdatesOnStartup();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
            SystemIconHelper.ApplyEmbeddedExeIcons(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            AppTheme.EnableAlwaysShowKeyboardCues(this);
        }

        private void InitializeUI()
        {
            const int contentWidth = 480;
            const int idealHeight = 576;
            int maxScreenHeight = Screen.PrimaryScreen.WorkingArea.Height - 40;
            int initialHeight = Math.Min(idealHeight, Math.Max(400, maxScreenHeight));

            this.ClientSize = new Size(contentWidth, initialHeight);
            this.MinimumSize = new Size(contentWidth + 16, 400);
            this.MaximumSize = new Size(contentWidth + 24, idealHeight + 40);
            this.FormBorderStyle = FormBorderStyle.Sizable;
            this.MaximizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);

            mainTip = new ToolTip();
            mainTip.AutoPopDelay = 12000;
            mainTip.InitialDelay = 300;
            mainTip.ReshowDelay = 150;
            mainTip.ShowAlways = true;

            // Top MenuStrip with Alt keyboard mnemonics
            menuStrip = new MenuStrip();
            menuStrip.ShowItemToolTips = true;

            languageMenuItem = new ToolStripMenuItem("&Language");
            langEnItem = new ToolStripMenuItem("&English");
            langEnItem.Click += delegate { SwitchLanguage(false); };
            langRuItem = new ToolStripMenuItem("&Русский");
            langRuItem.Click += delegate { SwitchLanguage(true); };
            languageMenuItem.DropDownItems.Add(langEnItem);
            languageMenuItem.DropDownItems.Add(langRuItem);

            printersMenuItem = new ToolStripMenuItem();
            printersMenuItem.Click += delegate { OpenPrintersManager(); };

            settingsMenuItem = new ToolStripMenuItem();
            settingsMenuItem.Click += delegate
            {
                using (SettingsForm settingsForm = new SettingsForm(this.Icon))
                {
                    if (settingsForm.ShowDialog(this) == DialogResult.OK)
                    {
                        AppSettings s = AppSettings.Load();
                        AppTheme.ApplyMode(s.ThemeMode);
                        ApplyThemeColors();
                        UpdateTelemetryUI(lastTelemetry);
                    }
                }
            };

            helpMenuItem = new ToolStripMenuItem();
            helpMenuItem.Click += delegate
            {
                using (HelpForm helpForm = new HelpForm(this.Icon))
                {
                    helpForm.ShowDialog(this);
                }
            };

            menuStrip.Items.Add(languageMenuItem);
            menuStrip.Items.Add(printersMenuItem);
            menuStrip.Items.Add(settingsMenuItem);
            menuStrip.Items.Add(helpMenuItem);
            this.MainMenuStrip = menuStrip;

            scrollContainer = new Panel();
            scrollContainer.Dock = DockStyle.Fill;
            scrollContainer.AutoScroll = true;
            this.Controls.Add(scrollContainer);
            this.Controls.Add(menuStrip);

            int padX = 14;
            int wFull = 450;

            // 1. Top Printer Bar
            printerBar = new CardPanel();
            printerBar.Location = new Point(padX, 8);
            printerBar.Size = new Size(wFull, 40);

            statusDotPanel = new Panel();
            statusDotPanel.Location = new Point(10, 14);
            statusDotPanel.Size = new Size(12, 12);
            statusDotPanel.BackColor = Color.Transparent;
            statusDotPanel.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(statusDotColor))
                {
                    e.Graphics.FillEllipse(b, 0, 0, 11, 11);
                }
            };
            printerBar.Controls.Add(statusDotPanel);

            ddPrinters = new ThemedDropdown();
            ddPrinters.Location = new Point(28, 7);
            ddPrinters.Size = new Size(204, 26);
            ddPrinters.TabIndex = 0;
            ddPrinters.SelectedIndexChanged += DdPrinters_SelectedIndexChanged;
            printerBar.Controls.Add(ddPrinters);

            lblPrinterIp = new Label();
            lblPrinterIp.Location = new Point(238, 10);
            lblPrinterIp.Size = new Size(116, 20);
            lblPrinterIp.BackColor = Color.Transparent;
            lblPrinterIp.TextAlign = ContentAlignment.MiddleLeft;
            lblPrinterIp.Text = "—";
            printerBar.Controls.Add(lblPrinterIp);

            lblNoPrintersPrompt = new Label();
            lblNoPrintersPrompt.Location = new Point(28, 9);
            lblNoPrintersPrompt.Size = new Size(320, 22);
            lblNoPrintersPrompt.BackColor = Color.Transparent;
            lblNoPrintersPrompt.TextAlign = ContentAlignment.MiddleLeft;
            lblNoPrintersPrompt.Cursor = Cursors.Hand;
            lblNoPrintersPrompt.Visible = false;
            lblNoPrintersPrompt.Click += delegate { OpenPrintersManager(); };
            printerBar.Controls.Add(lblNoPrintersPrompt);

            btnTopAction = new FlatRectButton();
            btnTopAction.Location = new Point(358, 7);
            btnTopAction.Size = new Size(84, 26);
            btnTopAction.TabIndex = 1;
            btnTopAction.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            btnTopAction.DrawBorder = true;
            btnTopAction.Click += BtnTopAction_Click;
            printerBar.Controls.Add(btnTopAction);

            scrollContainer.Controls.Add(printerBar);

            // 2. Drag-and-Drop Zone
            dropPanel = new Panel();
            dropPanel.Location = new Point(padX, 55);
            dropPanel.Size = new Size(wFull, 58);
            dropPanel.AllowDrop = true;
            dropPanel.Cursor = Cursors.Hand;
            dropPanel.TabStop = true;
            dropPanel.TabIndex = 2;
            dropPanel.Paint += DropPanel_Paint;
            dropPanel.DragEnter += DropPanel_DragEnter;
            dropPanel.DragLeave += DropPanel_DragLeave;
            dropPanel.DragDrop += DropPanel_DragDrop;
            dropPanel.Click += DropPanel_Click;
            dropPanel.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
                {
                    DropPanel_Click(s, EventArgs.Empty);
                    e.Handled = true;
                }
            };

            dropLabel = new Label();
            dropLabel.Dock = DockStyle.Fill;
            dropLabel.TextAlign = ContentAlignment.MiddleCenter;
            dropLabel.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            dropLabel.BackColor = Color.Transparent;
            dropLabel.Padding = new Padding(6);
            dropLabel.Click += DropPanel_Click;
            dropPanel.Controls.Add(dropLabel);
            scrollContainer.Controls.Add(dropPanel);

            // 3. Action Buttons: Convert (left) + Preview (right), then Camera (full width)
            int splitGap = 8;
            int halfBtnW = (wFull - splitGap) / 2;

            convertButton = new FlatRectButton();
            convertButton.Location = new Point(padX, 120);
            convertButton.Size = new Size(halfBtnW, 32);
            convertButton.TabIndex = 3;
            convertButton.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            convertButton.BackColor = AppTheme.AccentBlue;
            convertButton.ForeColor = Color.White;
            convertButton.Enabled = false;
            convertButton.Click += ConvertButton_Click;
            scrollContainer.Controls.Add(convertButton);

            previewButton = new FlatRectButton();
            previewButton.Location = new Point(padX + halfBtnW + splitGap, 120);
            previewButton.Size = new Size(wFull - halfBtnW - splitGap, 32);
            previewButton.TabIndex = 4;
            previewButton.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            previewButton.DrawBorder = true;
            previewButton.Enabled = false;
            previewButton.Click += PreviewButton_Click;
            scrollContainer.Controls.Add(previewButton);

            cameraButton = new FlatRectButton();
            cameraButton.Location = new Point(padX, 158);
            cameraButton.Size = new Size(wFull, 32);
            cameraButton.TabIndex = 5;
            cameraButton.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            cameraButton.DrawBorder = true;
            cameraButton.Enabled = false;
            cameraButton.Click += CameraButton_Click;
            scrollContainer.Controls.Add(cameraButton);

            // 4. Print Options & Upload Progress
            chkPrintNow = new CheckBox();
            chkPrintNow.Location = new Point(padX + 2, 195);
            chkPrintNow.Size = new Size(210, 20);
            chkPrintNow.TabIndex = 5;
            chkPrintNow.Checked = true;
            scrollContainer.Controls.Add(chkPrintNow);

            chkLeveling = new CheckBox();
            chkLeveling.Location = new Point(padX + 220, 195);
            chkLeveling.Size = new Size(228, 20);
            chkLeveling.TabIndex = 6;
            chkLeveling.Checked = false;
            scrollContainer.Controls.Add(chkLeveling);

            uploadProgressBar = new SlimProgressBar();
            uploadProgressBar.Location = new Point(padX, 218);
            uploadProgressBar.Size = new Size(wFull, 6);
            uploadProgressBar.FillColor = AppTheme.AccentBlue;
            uploadProgressBar.ProgressRatio = 0.0;
            scrollContainer.Controls.Add(uploadProgressBar);

            lblUploadStatus = new Label();
            lblUploadStatus.Location = new Point(padX, 226);
            lblUploadStatus.Size = new Size(wFull, 16);
            lblUploadStatus.Font = new Font("Segoe UI", 8F, FontStyle.Regular);
            lblUploadStatus.Text = string.Empty;
            scrollContainer.Controls.Add(lblUploadStatus);

            // Timer to clear upload/command status & reset progress bar after 60 seconds
            statusClearTimer = new System.Windows.Forms.Timer();
            statusClearTimer.Interval = 60000;
            statusClearTimer.Tick += delegate
            {
                statusClearTimer.Stop();
                if (!isUploading)
                {
                    uploadProgressBar.ProgressRatio = 0.0;
                    lblUploadStatus.Text = string.Empty;
                }
            };

            // 5. Compact Telemetry Cards
            BuildTelemetryCards(padX, 246, wFull);
        }

        private void BuildTelemetryCards(int startX, int startY, int wFull)
        {
            int gap = 8;
            int wHalf = (wFull - gap) / 2;

            cardStatus = new CardPanel();
            cardStatus.Location = new Point(startX, startY);
            cardStatus.Size = new Size(wFull, 62);

            lblCardStatusLine = new Label();
            lblCardStatusLine.Location = new Point(10, 8);
            lblCardStatusLine.Size = new Size(220, 18);
            lblCardStatusLine.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            lblCardStatusLine.BackColor = Color.Transparent;
            cardStatus.Controls.Add(lblCardStatusLine);

            lblCardFileName = new Label();
            lblCardFileName.Location = new Point(232, 8);
            lblCardFileName.Size = new Size(wFull - 242, 18);
            lblCardFileName.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            lblCardFileName.BackColor = Color.Transparent;
            lblCardFileName.TextAlign = ContentAlignment.MiddleRight;
            lblCardFileName.AutoEllipsis = true;
            cardStatus.Controls.Add(lblCardFileName);

            barPrintProgress = new SlimProgressBar();
            barPrintProgress.Location = new Point(10, 30);
            barPrintProgress.Size = new Size(wFull - 20, 6);
            barPrintProgress.FillColor = AppTheme.AccentBlue;
            cardStatus.Controls.Add(barPrintProgress);

            lblCardPercent = new Label();
            lblCardPercent.Location = new Point(10, 40);
            lblCardPercent.Size = new Size(120, 16);
            lblCardPercent.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblCardPercent.BackColor = Color.Transparent;
            cardStatus.Controls.Add(lblCardPercent);

            lblCardWeight = new Label();
            lblCardWeight.Location = new Point(wFull - 230, 40);
            lblCardWeight.Size = new Size(220, 16);
            lblCardWeight.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblCardWeight.BackColor = Color.Transparent;
            lblCardWeight.TextAlign = ContentAlignment.MiddleRight;
            cardStatus.Controls.Add(lblCardWeight);

            scrollContainer.Controls.Add(cardStatus);

            int row2Y = startY + 70;

            cardRem = new CardPanel();
            cardRem.Location = new Point(startX, row2Y);
            cardRem.Size = new Size(wHalf, 52);

            lblCardRemTop = new Label();
            lblCardRemTop.Location = new Point(10, 7);
            lblCardRemTop.Size = new Size(wHalf - 20, 16);
            lblCardRemTop.Font = new Font("Segoe UI", 8F, FontStyle.Bold);
            lblCardRemTop.BackColor = Color.Transparent;
            cardRem.Controls.Add(lblCardRemTop);

            lblCardRemEta = new Label();
            lblCardRemEta.Location = new Point(10, 24);
            lblCardRemEta.Size = new Size(wHalf - 20, 22);
            lblCardRemEta.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
            lblCardRemEta.BackColor = Color.Transparent;
            cardRem.Controls.Add(lblCardRemEta);

            scrollContainer.Controls.Add(cardRem);

            cardLayer = new CardPanel();
            cardLayer.Location = new Point(startX + wHalf + gap, row2Y);
            cardLayer.Size = new Size(wHalf, 52);

            lblCardLayerTop = new Label();
            lblCardLayerTop.Location = new Point(10, 7);
            lblCardLayerTop.Size = new Size(wHalf - 20, 16);
            lblCardLayerTop.Font = new Font("Segoe UI", 8F, FontStyle.Bold);
            lblCardLayerTop.BackColor = Color.Transparent;
            cardLayer.Controls.Add(lblCardLayerTop);

            lblCardLayerDur = new Label();
            lblCardLayerDur.Location = new Point(10, 24);
            lblCardLayerDur.Size = new Size(wHalf - 20, 22);
            lblCardLayerDur.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
            lblCardLayerDur.BackColor = Color.Transparent;
            cardLayer.Controls.Add(lblCardLayerDur);

            scrollContainer.Controls.Add(cardLayer);

            int row3Y = row2Y + 60;

            cardNozzle = new CardPanel();
            cardNozzle.Location = new Point(startX, row3Y);
            cardNozzle.Size = new Size(wHalf, 58);

            lblCardNozzleTitle = new Label();
            lblCardNozzleTitle.Location = new Point(10, 6);
            lblCardNozzleTitle.Size = new Size(wHalf - 20, 15);
            lblCardNozzleTitle.Font = new Font("Segoe UI", 7.5F, FontStyle.Bold);
            lblCardNozzleTitle.BackColor = Color.Transparent;
            cardNozzle.Controls.Add(lblCardNozzleTitle);

            lblCardNozzleVal = new Label();
            lblCardNozzleVal.Location = new Point(9, 21);
            lblCardNozzleVal.Size = new Size(wHalf - 18, 22);
            lblCardNozzleVal.Font = new Font("Segoe UI", 11.5F, FontStyle.Bold);
            lblCardNozzleVal.BackColor = Color.Transparent;
            cardNozzle.Controls.Add(lblCardNozzleVal);

            barNozzle = new SlimProgressBar();
            barNozzle.Location = new Point(10, 46);
            barNozzle.Size = new Size(wHalf - 20, 5);
            barNozzle.FillColor = AppTheme.AccentOrange;
            cardNozzle.Controls.Add(barNozzle);

            scrollContainer.Controls.Add(cardNozzle);

            cardBed = new CardPanel();
            cardBed.Location = new Point(startX + wHalf + gap, row3Y);
            cardBed.Size = new Size(wHalf, 58);

            lblCardBedTitle = new Label();
            lblCardBedTitle.Location = new Point(10, 6);
            lblCardBedTitle.Size = new Size(wHalf - 20, 15);
            lblCardBedTitle.Font = new Font("Segoe UI", 7.5F, FontStyle.Bold);
            lblCardBedTitle.BackColor = Color.Transparent;
            cardBed.Controls.Add(lblCardBedTitle);

            lblCardBedVal = new Label();
            lblCardBedVal.Location = new Point(9, 21);
            lblCardBedVal.Size = new Size(wHalf - 18, 22);
            lblCardBedVal.Font = new Font("Segoe UI", 11.5F, FontStyle.Bold);
            lblCardBedVal.BackColor = Color.Transparent;
            cardBed.Controls.Add(lblCardBedVal);

            barBed = new SlimProgressBar();
            barBed.Location = new Point(10, 46);
            barBed.Size = new Size(wHalf - 20, 5);
            barBed.FillColor = AppTheme.AccentBlue;
            cardBed.Controls.Add(barBed);

            scrollContainer.Controls.Add(cardBed);

            int row4Y = row3Y + 66;

            btnPause = new FlatRectButton();
            btnPause.Location = new Point(startX, row4Y);
            btnPause.Size = new Size(wHalf, 34);
            btnPause.TabIndex = 7;
            btnPause.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnPause.DrawBorder = true;
            btnPause.Enabled = false;
            btnPause.Click += BtnPause_Click;
            scrollContainer.Controls.Add(btnPause);

            btnStop = new FlatRectButton();
            btnStop.Location = new Point(startX + wHalf + gap, row4Y);
            btnStop.Size = new Size(wHalf, 34);
            btnStop.TabIndex = 8;
            btnStop.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnStop.BackColor = AppTheme.AccentRed;
            btnStop.ForeColor = Color.White;
            btnStop.Enabled = false;
            btnStop.Click += BtnStop_Click;
            scrollContainer.Controls.Add(btnStop);

            int row5Y = row4Y + 42;

            printButton = new FlatRectButton();
            printButton.Location = new Point(startX, row5Y);
            printButton.Size = new Size(wFull, 51);
            printButton.TabIndex = 9;
            printButton.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
            printButton.BackColor = AppTheme.AccentGreen;
            printButton.ForeColor = Color.White;
            printButton.Enabled = false;
            printButton.Click += PrintButton_Click;
            scrollContainer.Controls.Add(printButton);

            Panel bottomSpacer = new Panel();
            bottomSpacer.Location = new Point(startX, row5Y + 56);
            bottomSpacer.Size = new Size(10, 8);
            scrollContainer.Controls.Add(bottomSpacer);
        }

        private void ApplyThemeColors()
        {
            this.BackColor = AppTheme.WindowBg;
            this.ForeColor = AppTheme.TextPrimary;
            AppTheme.ApplyTitleBarTheme(this);

            menuStrip.BackColor = AppTheme.MenuBg;
            menuStrip.ForeColor = AppTheme.TextPrimary;
            menuStrip.Renderer = new ThemedMenuRenderer();

            scrollContainer.BackColor = AppTheme.WindowBg;
            printerBar.BackColor = AppTheme.CardBg;
            ddPrinters.RefreshMenuTheme();
            lblPrinterIp.ForeColor = AppTheme.TextMuted;
            lblNoPrintersPrompt.ForeColor = AppTheme.TextMuted;
            btnTopAction.BackColor = AppTheme.SecondaryBtnBg;
            btnTopAction.ForeColor = AppTheme.SecondaryBtnText;

            dropPanel.BackColor = AppTheme.WindowBg;
            dropLabel.ForeColor = string.IsNullOrEmpty(selectedFilePath) ? AppTheme.TextMuted : AppTheme.TextPrimary;
            dropPanel.Invalidate();

            chkPrintNow.ForeColor = AppTheme.TextPrimary;
            chkLeveling.ForeColor = AppTheme.TextPrimary;
            lblUploadStatus.ForeColor = AppTheme.TextMuted;

            cardStatus.BackColor = AppTheme.CardBg;
            lblCardFileName.ForeColor = AppTheme.TextPrimary;
            lblCardPercent.ForeColor = AppTheme.TextMuted;
            lblCardWeight.ForeColor = AppTheme.TextMuted;

            cardRem.BackColor = AppTheme.CardBg;
            lblCardRemTop.ForeColor = AppTheme.TextMuted;
            lblCardRemEta.ForeColor = AppTheme.TextPrimary;

            cardLayer.BackColor = AppTheme.CardBg;
            lblCardLayerTop.ForeColor = AppTheme.TextMuted;
            lblCardLayerDur.ForeColor = AppTheme.TextPrimary;

            cardNozzle.BackColor = AppTheme.CardBg;
            lblCardNozzleTitle.ForeColor = AppTheme.TextMuted;
            lblCardNozzleVal.ForeColor = AppTheme.TextPrimary;

            cardBed.BackColor = AppTheme.CardBg;
            lblCardBedTitle.ForeColor = AppTheme.TextMuted;
            lblCardBedVal.ForeColor = AppTheme.TextPrimary;

            previewButton.BackColor = AppTheme.SecondaryBtnBg;
            previewButton.ForeColor = AppTheme.SecondaryBtnText;
            cameraButton.BackColor = AppTheme.SecondaryBtnBg;
            cameraButton.ForeColor = AppTheme.SecondaryBtnText;
            btnPause.BackColor = AppTheme.SecondaryBtnBg;
            btnPause.ForeColor = AppTheme.SecondaryBtnText;

            this.Invalidate(true);
        }

        private void ApplyTooltipsAndAccessibility()
        {
            languageMenuItem.ToolTipText = Strings.TipMenuLanguage;
            printersMenuItem.ToolTipText = Strings.TipMenuPrinters;
            settingsMenuItem.ToolTipText = Strings.TipMenuSettings;
            helpMenuItem.ToolTipText = Strings.TipMenuHelp;

            mainTip.SetToolTip(statusDotPanel, Strings.TipStatusDot);
            mainTip.SetToolTip(ddPrinters, Strings.TipPrinterSelect);
            mainTip.SetToolTip(lblPrinterIp, Strings.TipPrinterIp);
            mainTip.SetToolTip(lblNoPrintersPrompt, Strings.TipAddPrinter);
            mainTip.SetToolTip(btnTopAction, printerStore.Printers.Count == 0 ? Strings.TipAddPrinter : Strings.TipRefresh);

            mainTip.SetToolTip(dropPanel, Strings.TipDropZone);
            mainTip.SetToolTip(dropLabel, Strings.TipDropZone);
            mainTip.SetToolTip(convertButton, Strings.TipConvertBtn);
            mainTip.SetToolTip(previewButton, Strings.TipPreviewBtn);
            mainTip.SetToolTip(cameraButton, Strings.TipCameraBtn);
            mainTip.SetToolTip(printButton, Strings.TipPrintBtn);
            mainTip.SetToolTip(chkPrintNow, Strings.TipPrintNow);
            mainTip.SetToolTip(chkLeveling, Strings.TooltipLeveling);
            mainTip.SetToolTip(uploadProgressBar, Strings.TipUploadProgress);

            mainTip.SetToolTip(cardStatus, Strings.TipCardStatus);
            mainTip.SetToolTip(cardRem, Strings.TipCardRemaining);
            mainTip.SetToolTip(cardLayer, Strings.TipCardLayer);
            mainTip.SetToolTip(cardNozzle, Strings.TipCardNozzle);
            mainTip.SetToolTip(cardBed, Strings.TipCardBed);
            mainTip.SetToolTip(btnPause, Strings.TipPauseBtn);
            mainTip.SetToolTip(btnStop, Strings.TipStopBtn);

            // Screen-reader accessible names & descriptions
            ddPrinters.AccessibleName = Strings.TipPrinterSelect;
            btnTopAction.AccessibleName = btnTopAction.Text;
            dropPanel.AccessibleName = Strings.TipDropZone;
            convertButton.AccessibleName = convertButton.Text;
            convertButton.AccessibleDescription = Strings.TipConvertBtn;
            printButton.AccessibleName = printButton.Text;
            printButton.AccessibleDescription = Strings.TipPrintBtn;
            chkPrintNow.AccessibleDescription = Strings.TipPrintNow;
            chkLeveling.AccessibleDescription = Strings.TooltipLeveling;
            btnPause.AccessibleDescription = Strings.TipPauseBtn;
            btnStop.AccessibleDescription = Strings.TipStopBtn;
        }

        private void CheckAutoUpdatesOnStartup()
        {
            AppSettings s = AppSettings.Load();
            if (!s.AutoCheckUpdates) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = GitHubUpdater.CheckForUpdates();
                if (res.Ok && res.HasUpdate && !this.IsDisposed && this.IsHandleCreated)
                {
                    this.BeginInvoke(new Action(delegate
                    {
                        DialogResult dr = MessageBox.Show(
                            string.Format(Strings.MsgUpdateAvailableFormat, res.LatestVersion, GitHubUpdater.CurrentVersion),
                            Strings.TitleUpdateCheck,
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Information);
                        if (dr == DialogResult.Yes)
                        {
                            GitHubUpdater.OpenUrl(res.ReleaseUrl);
                        }
                    }));
                }
            });
        }

        private void OpenPrintersManager()
        {
            using (PrintersManagerForm form = new PrintersManagerForm(printerStore, this.Icon))
            {
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    PrinterStorage.Save(printerStore);
                    ReloadPrinterDropdown();
                    UpdatePollingInterval();
                    ApplyTooltipsAndAccessibility();
                    ResetTelemetryUI();
                    TriggerPollNow();
                }
            }
        }

        private void BtnTopAction_Click(object sender, EventArgs e)
        {
            if (printerStore.Printers.Count == 0) OpenPrintersManager();
            else TriggerPollNow();
        }

        private void StartPollingTimer()
        {
            pollTimer = new System.Windows.Forms.Timer();
            UpdatePollingInterval();
            pollTimer.Tick += delegate
            {
                if (!isUploading && !isSendingCommand && this.Visible && this.WindowState != FormWindowState.Minimized)
                {
                    TriggerPollNow();
                }
            };
            pollTimer.Start();
        }

        private void UpdatePollingInterval()
        {
            if (pollTimer == null) return;
            PrinterConfig p = GetSelectedPrinter();
            int sec = (p != null && p.PollIntervalSeconds >= 15) ? p.PollIntervalSeconds : 15;
            pollTimer.Interval = sec * 1000;
        }

        private PrinterConfig GetSelectedPrinter()
        {
            int idx = ddPrinters.SelectedIndex;
            if (idx >= 0 && idx < printerStore.Printers.Count) return printerStore.Printers[idx];
            return null;
        }

        private void ReloadPrinterDropdown()
        {
            ddPrinters.SelectedIndexChanged -= DdPrinters_SelectedIndexChanged;

            bool hasPrinters = (printerStore.Printers.Count > 0);
            ddPrinters.Visible = hasPrinters;
            lblPrinterIp.Visible = hasPrinters;
            lblNoPrintersPrompt.Visible = !hasPrinters;

            if (hasPrinters)
            {
                List<string> names = new List<string>();
                int selectIdx = -1;
                for (int i = 0; i < printerStore.Printers.Count; i++)
                {
                    PrinterConfig p = printerStore.Printers[i];
                    names.Add(p.DisplayNameOnly());
                    if (string.Equals(p.Id, printerStore.LastSelectedPrinterId, StringComparison.OrdinalIgnoreCase))
                        selectIdx = i;
                }
                if (selectIdx < 0) selectIdx = 0;
                ddPrinters.SetItems(names, selectIdx);

                PrinterConfig current = GetSelectedPrinter();
                lblPrinterIp.Text = current != null ? current.IpAddress : "—";
                btnTopAction.Text = Strings.BtnRefresh;
            }
            else
            {
                ddPrinters.SetItems(new string[0], -1);
                lblNoPrintersPrompt.Text = Strings.PromptAddPrinter;
                btnTopAction.Text = Strings.BtnAdd;
                lblPrinterIp.Text = "—";
            }

            UpdateActionButtonsState();
            ddPrinters.SelectedIndexChanged += DdPrinters_SelectedIndexChanged;
        }

        private void DdPrinters_SelectedIndexChanged(object sender, EventArgs e)
        {
            PrinterConfig p = GetSelectedPrinter();
            if (p != null)
            {
                printerStore.LastSelectedPrinterId = p.Id;
                PrinterStorage.Save(printerStore);
                lblPrinterIp.Text = p.IpAddress;
            }
            else
            {
                lblPrinterIp.Text = "—";
            }

            UpdatePollingInterval();
            UpdateActionButtonsState();
            ResetTelemetryUI();
            TriggerPollNow();
        }

        private void ResetTelemetryUI()
        {
            lastTelemetry = new PrinterTelemetry();
            UpdateTelemetryUI(lastTelemetry);
        }

        private void TriggerPollNow()
        {
            if (isUploading) return;
            PrinterConfig p = GetSelectedPrinter();
            if (p == null || string.IsNullOrEmpty(p.IpAddress))
            {
                ResetTelemetryUI();
                return;
            }

            if (Interlocked.CompareExchange(ref isPollingFlag, 1, 0) != 0) return;

            PrinterConfig snapshot = new PrinterConfig
            {
                Id = p.Id,
                Name = p.Name,
                IpAddress = p.IpAddress,
                SerialNumber = p.SerialNumber,
                CheckCode = p.CheckCode,
                PollIntervalSeconds = p.PollIntervalSeconds
            };

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    PrinterTelemetry tel = FlashForgeClient.FetchStatus(snapshot);
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        this.BeginInvoke(new Action(delegate
                        {
                            PrinterConfig active = GetSelectedPrinter();
                            if (active != null && active.Id == snapshot.Id)
                            {
                                if (tel.Connected && string.IsNullOrEmpty(active.Name) && !string.IsNullOrEmpty(tel.PrinterName))
                                {
                                    active.Name = tel.PrinterName;
                                    PrinterStorage.Save(printerStore);
                                    ReloadPrinterDropdown();
                                }
                                lastTelemetry = tel;
                                UpdateTelemetryUI(tel);
                            }
                        }));
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref isPollingFlag, 0);
                }
            });
        }

        private void UpdateTelemetryUI(PrinterTelemetry t)
        {
            Color statusTextColor;
            if (!t.Connected)
            {
                statusDotColor = AppTheme.AccentRed;
                statusTextColor = AppTheme.AccentRed;
            }
            else if (t.Status == "printing")
            {
                statusDotColor = AppTheme.AccentGreen;
                statusTextColor = AppTheme.AccentBlue;
            }
            else if (t.Status == "paused")
            {
                statusDotColor = AppTheme.AccentYellow;
                statusTextColor = AppTheme.AccentYellow;
            }
            else if (t.Status == "error")
            {
                statusDotColor = AppTheme.AccentRed;
                statusTextColor = AppTheme.AccentRed;
            }
            else
            {
                statusDotColor = AppTheme.AccentGreen;
                statusTextColor = AppTheme.AccentGreen;
            }
            statusDotPanel.Invalidate();

            bool isActiveJob = t.Connected && (t.Status == "printing" || t.Status == "paused");
            lblCardStatusLine.ForeColor = statusTextColor;
            lblCardStatusLine.Text = string.Format("{0}: {1}", Strings.CardStatusTitle, Strings.FormatStatusBadge(t.Status));

            lblCardFileName.Text = (isActiveJob && !string.IsNullOrEmpty(t.FileName)) ? t.FileName : "—";

            double progRatio = 0.0;
            string progText = "—";
            if (isActiveJob && t.ProgressPercent.HasValue)
            {
                int pct = (int)Math.Round(t.ProgressPercent.Value);
                if (pct < 0) pct = 0;
                if (pct > 100) pct = 100;
                progRatio = pct / 100.0;
                progText = pct.ToString() + "%";
            }
            barPrintProgress.ProgressRatio = progRatio;
            lblCardPercent.Text = progText;

            string weightVal = (isActiveJob && t.WeightGrams.HasValue && t.WeightGrams.Value > 0)
                ? string.Format("{0} {1}", (int)Math.Ceiling(t.WeightGrams.Value), Strings.UnitGrams)
                : "—";
            lblCardWeight.Text = string.Format("{0}: {1}", Strings.CardModelWeightPrefix, weightVal);

            if (isActiveJob && t.RemainingSeconds.HasValue && t.RemainingSeconds.Value > 0)
            {
                lblCardRemTop.Text = string.Format("{0}: {1}", Strings.CardRemainingTitle, FormatDuration(t.RemainingSeconds.Value));
                DateTime eta = DateTime.Now.AddSeconds(t.RemainingSeconds.Value);
                lblCardRemEta.Text = string.Format("{0} {1:HH:mm}", Strings.TelEtaPrefix, eta);
            }
            else
            {
                lblCardRemTop.Text = string.Format("{0}: —", Strings.CardRemainingTitle);
                lblCardRemEta.Text = "—";
            }

            if (isActiveJob && t.CurrentLayer.HasValue && t.TotalLayers.HasValue && t.TotalLayers.Value > 0)
                lblCardLayerTop.Text = string.Format("{0}: {1}/{2}", Strings.CardLayerTitle, t.CurrentLayer.Value, t.TotalLayers.Value);
            else
                lblCardLayerTop.Text = string.Format("{0}: —", Strings.CardLayerTitle);

            if (isActiveJob && t.DurationSeconds.HasValue && t.DurationSeconds.Value > 0)
                lblCardLayerDur.Text = string.Format("{0}: {1}", Strings.CardElapsedPrefix, FormatDuration(t.DurationSeconds.Value));
            else
                lblCardLayerDur.Text = "—";

            if (t.Connected && t.NozzleTemp.HasValue)
            {
                double cur = t.NozzleTemp.Value;
                double tgt = t.NozzleTarget.HasValue ? t.NozzleTarget.Value : 0.0;
                lblCardNozzleVal.Text = string.Format("{0:0}/{1:0}°", cur, tgt);
                double denom = tgt > 0 ? Math.Max(tgt, 260.0) : 280.0;
                barNozzle.ProgressRatio = Math.Min(1.0, Math.Max(0.0, cur / denom));
            }
            else
            {
                lblCardNozzleVal.Text = "—";
                barNozzle.ProgressRatio = 0.0;
            }

            if (t.Connected && t.BedTemp.HasValue)
            {
                double cur = t.BedTemp.Value;
                double tgt = t.BedTarget.HasValue ? t.BedTarget.Value : 0.0;
                lblCardBedVal.Text = string.Format("{0:0}/{1:0}°", cur, tgt);
                double denom = tgt > 0 ? Math.Max(tgt, 100.0) : 110.0;
                barBed.ProgressRatio = Math.Min(1.0, Math.Max(0.0, cur / denom));
            }
            else
            {
                lblCardBedVal.Text = "—";
                barBed.ProgressRatio = 0.0;
            }

            btnPause.Text = (t.Status == "paused") ? Strings.BtnResume : Strings.BtnPause;
            btnPause.Enabled = (isActiveJob && !isUploading && !isSendingCommand);
            btnStop.Enabled = (isActiveJob && !isUploading && !isSendingCommand);
            UpdateActionButtonsState();
        }

        private void ScheduleStatusClear()
        {
            statusClearTimer.Stop();
            statusClearTimer.Start();
        }

        private void BtnPause_Click(object sender, EventArgs e)
        {
            PrinterConfig printer = GetSelectedPrinter();
            if (printer == null || isSendingCommand) return;

            string action = (lastTelemetry.Status == "paused") ? "continue" : "pause";
            ExecutePrinterControlCommand(printer, action);
        }

        private void BtnStop_Click(object sender, EventArgs e)
        {
            PrinterConfig printer = GetSelectedPrinter();
            if (printer == null || isSendingCommand) return;

            DialogResult confirm = MessageBox.Show(
                Strings.MsgConfirmStopPrint,
                Strings.TitleConfirmStop,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (confirm == DialogResult.Yes)
            {
                ExecutePrinterControlCommand(printer, "cancel");
            }
        }

        private void ExecutePrinterControlCommand(PrinterConfig printer, string action)
        {
            isSendingCommand = true;
            btnPause.Enabled = false;
            btnStop.Enabled = false;

            ThreadPool.QueueUserWorkItem(delegate
            {
                CommandResult res = FlashForgeClient.SendControlCommand(printer, action);
                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    this.BeginInvoke(new Action(delegate
                    {
                        isSendingCommand = false;
                        if (res.Ok)
                        {
                            SystemSounds.Asterisk.Play();
                            lblUploadStatus.ForeColor = AppTheme.AccentGreen;
                            lblUploadStatus.Text = Strings.MsgCommandSent;
                            ScheduleStatusClear();
                            TriggerPollNow();
                        }
                        else
                        {
                            SystemSounds.Hand.Play();
                            lblUploadStatus.ForeColor = AppTheme.AccentRed;
                            lblUploadStatus.Text = string.Format("{0}: {1}", Strings.MsgCommandFailed, res.Message);
                            ScheduleStatusClear();
                            UpdateTelemetryUI(lastTelemetry);
                        }
                    }));
                }
            });
        }

        private string FormatDuration(int totalSeconds)
        {
            int hours = totalSeconds / 3600;
            int mins = (totalSeconds % 3600) / 60;
            if (hours > 0) return string.Format("{0}{1} {2}{3}", hours, Strings.UnitHour, mins, Strings.UnitMin);
            return string.Format("{0}{1}", mins, Strings.UnitMin);
        }

        private void SwitchLanguage(bool russian)
        {
            Program.IsRussian = russian;
            AppSettings settings = AppSettings.Load();
            settings.Language = russian ? "ru" : "en";
            settings.Save();
            ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            this.Text = Strings.AppTitle;
            printersMenuItem.Text = Strings.MenuPrinters;
            settingsMenuItem.Text = Strings.MenuSettings;
            helpMenuItem.Text = Strings.MenuHelp;
            lblNoPrintersPrompt.Text = Strings.PromptAddPrinter;
            btnTopAction.Text = (printerStore.Printers.Count == 0) ? Strings.BtnAdd : Strings.BtnRefresh;
            convertButton.Text = Strings.BtnConvert;
            previewButton.Text = Strings.BtnPreview;
            cameraButton.Text = Strings.BtnCamera;
            printButton.Text = Strings.BtnPrint;
            chkPrintNow.Text = Strings.ChkPrintNow;
            chkLeveling.Text = Strings.ChkLeveling;

            lblCardNozzleTitle.Text = Strings.CardNozzleTitle;
            lblCardBedTitle.Text = Strings.CardBedTitle;
            btnStop.Text = Strings.BtnStop;

            langEnItem.Checked = !Program.IsRussian;
            langRuItem.Checked = Program.IsRussian;

            if (string.IsNullOrEmpty(selectedFilePath))
            {
                dropLabel.ForeColor = AppTheme.TextMuted;
                dropLabel.Text = Strings.DropZonePrompt;
            }
            else
            {
                dropLabel.ForeColor = AppTheme.TextPrimary;
                dropLabel.Text = string.Format("{0}\n{1}", Strings.DropZoneSelectedPrefix, Path.GetFileName(selectedFilePath));
            }

            ApplyTooltipsAndAccessibility();
            UpdateTelemetryUI(lastTelemetry);
        }

        private void TryApplySystemPrinterIcon()
        {
            Icon exeIcon = SystemIconHelper.GetEmbeddedExeIcon();
            if (exeIcon != null)
            {
                this.Icon = exeIcon;
                return;
            }

            Icon printerIcon = SystemIconHelper.GetPrinterIcon();
            if (printerIcon != null) this.Icon = printerIcon;
        }

        private void DropPanel_Paint(object sender, PaintEventArgs e)
        {
            Color bg = isDragHover
                ? (AppTheme.IsDark ? Color.FromArgb(40, 56, 74) : Color.FromArgb(235, 245, 255))
                : AppTheme.CardBg;

            Color borderColor = isDragHover
                ? AppTheme.AccentBlue
                : (string.IsNullOrEmpty(selectedFilePath) ? AppTheme.CardBorder : AppTheme.AccentGreen);

            Rectangle rect = new Rectangle(0, 0, dropPanel.Width - 1, dropPanel.Height - 1);
            using (SolidBrush fill = new SolidBrush(bg))
            using (Pen pen = new Pen(borderColor, 1.5f))
            {
                pen.DashStyle = DashStyle.Dash;
                e.Graphics.FillRectangle(fill, dropPanel.ClientRectangle);
                e.Graphics.DrawRectangle(pen, rect);
            }
        }

        private void DropPanel_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0)
                {
                    e.Effect = DragDropEffects.Copy;
                    isDragHover = true;
                    dropPanel.Invalidate();
                    return;
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private void DropPanel_DragLeave(object sender, EventArgs e)
        {
            isDragHover = false;
            dropPanel.Invalidate();
        }

        private void DropPanel_DragDrop(object sender, DragEventArgs e)
        {
            isDragHover = false;
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0) SetSelectedFile(files[0]);
            dropPanel.Invalidate();
        }

        private void DropPanel_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = Strings.OpenDialogFilter;
                ofd.Title = Strings.OpenDialogTitle;
                if (ofd.ShowDialog(this) == DialogResult.OK) SetSelectedFile(ofd.FileName);
            }
        }

        private void SetSelectedFile(string path)
        {
            string ext = Path.GetExtension(path);
            bool isGcode = string.Equals(ext, ".gcode", StringComparison.OrdinalIgnoreCase);
            bool is3mf = string.Equals(ext, ".3mf", StringComparison.OrdinalIgnoreCase);
            bool isGx = string.Equals(ext, ".gx", StringComparison.OrdinalIgnoreCase);

            if (!File.Exists(path) || (!isGcode && !is3mf && !isGx))
            {
                SystemSounds.Hand.Play();
                MessageBox.Show(Strings.MsgInvalidFile, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
                dropPanel.Invalidate();
                return;
            }

            selectedFilePath = path;
            localThumbnailBytes = ThumbnailHelper.ExtractFromLocalFile(path);
            dropLabel.ForeColor = AppTheme.TextPrimary;
            dropLabel.Text = string.Format("{0}\n{1}", Strings.DropZoneSelectedPrefix, Path.GetFileName(path));
            statusClearTimer.Stop();
            uploadProgressBar.ProgressRatio = 0.0;
            lblUploadStatus.Text = string.Empty;
            UpdateActionButtonsState();
            dropPanel.Invalidate();
        }

        private void UpdateActionButtonsState()
        {
            bool hasFile = !string.IsNullOrEmpty(selectedFilePath) && File.Exists(selectedFilePath);
            bool isGcode = hasFile && string.Equals(Path.GetExtension(selectedFilePath), ".gcode", StringComparison.OrdinalIgnoreCase);
            bool hasPrinter = (GetSelectedPrinter() != null);

            convertButton.Enabled = (!isUploading && isGcode);
            convertButton.BackColor = AppTheme.AccentBlue;

            bool hasActivePrinterFile = (lastTelemetry != null && lastTelemetry.Connected && !string.IsNullOrEmpty(lastTelemetry.FileName) &&
                                         (lastTelemetry.Status == "printing" || lastTelemetry.Status == "paused"));
            previewButton.Enabled = (!isUploading && (localThumbnailBytes != null || hasActivePrinterFile));
            previewButton.BackColor = AppTheme.SecondaryBtnBg;
            previewButton.ForeColor = AppTheme.SecondaryBtnText;

            bool hasCamera = (lastTelemetry != null && lastTelemetry.Connected &&
                              !string.IsNullOrEmpty(lastTelemetry.CameraStreamUrl) &&
                              CameraBrowserHelper.IsAvailable());
            cameraButton.Enabled = (!isUploading && hasCamera);
            cameraButton.BackColor = AppTheme.SecondaryBtnBg;
            cameraButton.ForeColor = AppTheme.SecondaryBtnText;

            printButton.Enabled = (!isUploading && hasFile && hasPrinter);
            printButton.BackColor = AppTheme.AccentGreen;
        }

        private void CameraButton_Click(object sender, EventArgs e)
        {
            if (lastTelemetry == null || string.IsNullOrEmpty(lastTelemetry.CameraStreamUrl)) return;
            if (!CameraBrowserHelper.OpenCameraPopup(lastTelemetry.CameraStreamUrl))
            {
                SystemSounds.Hand.Play();
                MessageBox.Show(Strings.MsgCameraError, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void PreviewButton_Click(object sender, EventArgs e)
        {
            if (localThumbnailBytes != null)
            {
                using (PreviewForm pf = new PreviewForm(localThumbnailBytes, Path.GetFileName(selectedFilePath), this.Icon))
                {
                    pf.ShowDialog(this);
                }
                return;
            }

            PrinterConfig printer = GetSelectedPrinter();
            if (printer != null && lastTelemetry != null && lastTelemetry.Connected && !string.IsNullOrEmpty(lastTelemetry.FileName))
            {
                string activeFile = lastTelemetry.FileName;
                previewButton.Enabled = false;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    byte[] remoteBytes = FlashForgeClient.FetchThumbnailFromPrinter(printer, activeFile);
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        this.BeginInvoke(new Action(delegate
                        {
                            UpdateActionButtonsState();
                            if (remoteBytes != null && remoteBytes.Length > 32)
                            {
                                using (PreviewForm pf = new PreviewForm(remoteBytes, activeFile, this.Icon))
                                {
                                    pf.ShowDialog(this);
                                }
                            }
                            else
                            {
                                SystemSounds.Hand.Play();
                                MessageBox.Show(Strings.MsgNoThumbnail, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Information);
                            }
                        }));
                    }
                });
            }
        }

        private void ConvertButton_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(selectedFilePath)) return;
            Program.RunSingleFileWithMessageBox(selectedFilePath, true);
        }

        private void PrintButton_Click(object sender, EventArgs e)
        {
            PrinterConfig printer = GetSelectedPrinter();
            if (printer == null)
            {
                MessageBox.Show(Strings.MsgNoPrinterSelected, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.IsNullOrEmpty(selectedFilePath) || !File.Exists(selectedFilePath)) return;

            if (string.Equals(Path.GetExtension(selectedFilePath), ".3mf", StringComparison.OrdinalIgnoreCase))
            {
                if (!ThreeMfValidator.ContainsPrintableGcode(selectedFilePath))
                {
                    SystemSounds.Hand.Play();
                    MessageBox.Show(Strings.Msg3mfNotSliced, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            isUploading = true;
            statusClearTimer.Stop();
            UpdateActionButtonsState();
            UpdateTelemetryUI(lastTelemetry);
            uploadProgressBar.ProgressRatio = 0.0;
            lblUploadStatus.ForeColor = AppTheme.AccentBlue;
            lblUploadStatus.Text = Strings.UploadStarting;

            string fileToSend = selectedFilePath;
            bool printNow = chkPrintNow.Checked;
            bool leveling = chkLeveling.Checked;

            ThreadPool.QueueUserWorkItem(delegate
            {
                CommandResult res = FlashForgeClient.UploadFile(
                    printer, fileToSend, printNow, leveling,
                    delegate(int pct)
                    {
                        if (!this.IsDisposed && this.IsHandleCreated)
                        {
                            this.BeginInvoke(new Action(delegate
                            {
                                uploadProgressBar.ProgressRatio = Math.Max(0, Math.Min(100, pct)) / 100.0;
                                lblUploadStatus.Text = string.Format("{0}: {1}%", Strings.UploadInProgress, pct);
                            }));
                        }
                    });

                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    this.BeginInvoke(new Action(delegate
                    {
                        isUploading = false;
                        UpdateActionButtonsState();
                        UpdateTelemetryUI(lastTelemetry);
                        if (res.Ok)
                        {
                            uploadProgressBar.ProgressRatio = 1.0;
                            lblUploadStatus.ForeColor = AppTheme.AccentGreen;
                            lblUploadStatus.Text = Strings.UploadSuccess;
                            SystemSounds.Asterisk.Play();
                            ScheduleStatusClear();
                            TriggerPollNow();
                        }
                        else
                        {
                            lblUploadStatus.ForeColor = AppTheme.AccentRed;
                            lblUploadStatus.Text = string.Format("{0}: {1}", Strings.UploadFailed, res.Message);
                            SystemSounds.Hand.Play();
                            ScheduleStatusClear();
                        }
                    }));
                }
            });
        }
    }

    // ========================================================================
    // Printers Manager Dialog (Up to 8 Printers, Per-Printer Poll Interval)
    // ========================================================================
    internal class PrintersManagerForm : Form
    {
        private PrinterStoreData store;
        private ListBox lstPrinters;
        private TextBox txtName;
        private TextBox txtIp;
        private TextBox txtSerial;
        private TextBox txtCheckCode;
        private ThemedDropdown ddPollInterval;
        private FlatRectButton btnAdd;
        private FlatRectButton btnSaveItem;
        private FlatRectButton btnDelete;

        public PrintersManagerForm(PrinterStoreData storeData, Icon parentIcon)
        {
            store = storeData;
            InitializeUI(parentIcon);
            RefreshList(-1);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
        }

        private void InitializeUI(Icon parentIcon)
        {
            this.Text = Strings.PrintersWindowTitle;
            this.ClientSize = new Size(520, 356);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = AppTheme.WindowBg;
            this.ForeColor = AppTheme.TextPrimary;
            if (parentIcon != null) this.Icon = parentIcon;

            ToolTip tip = new ToolTip();
            tip.AutoPopDelay = 12000;
            tip.InitialDelay = 300;

            lstPrinters = new ListBox();
            lstPrinters.Location = new Point(16, 16);
            lstPrinters.Size = new Size(210, 276);
            lstPrinters.BackColor = AppTheme.InputBg;
            lstPrinters.ForeColor = AppTheme.TextPrimary;
            lstPrinters.BorderStyle = BorderStyle.FixedSingle;
            lstPrinters.SelectedIndexChanged += LstPrinters_SelectedIndexChanged;
            tip.SetToolTip(lstPrinters, Strings.TipPrintersList);
            this.Controls.Add(lstPrinters);

            int rx = 240;
            AddLabel(Strings.LblPrinterName, rx, 14);
            txtName = AddTextBox(rx, 36, 260);
            tip.SetToolTip(txtName, Strings.TipPrinterNameField);

            AddLabel(Strings.LblPrinterIp, rx, 66);
            txtIp = AddTextBox(rx, 88, 260);
            tip.SetToolTip(txtIp, Strings.TipPrinterIpField);
            txtIp.KeyPress += delegate(object s, KeyPressEventArgs e)
            {
                if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && e.KeyChar != '.')
                    e.Handled = true;
            };

            AddLabel(Strings.LblPrinterSerial, rx, 118);
            txtSerial = AddTextBox(rx, 140, 260);
            tip.SetToolTip(txtSerial, Strings.TipPrinterSerialField);

            AddLabel(Strings.LblPrinterCheckCode, rx, 170);
            txtCheckCode = AddTextBox(rx, 192, 260);
            tip.SetToolTip(txtCheckCode, Strings.TipPrinterCheckCodeField);

            AddLabel(Strings.LblPollInterval, rx, 224);
            ddPollInterval = new ThemedDropdown();
            ddPollInterval.Location = new Point(rx, 246);
            ddPollInterval.Size = new Size(260, 26);
            ddPollInterval.SetItems(new string[] { Strings.PollOption15s, Strings.PollOption1m, Strings.PollOption5m }, 0);
            tip.SetToolTip(ddPollInterval, Strings.TipPollInterval);
            this.Controls.Add(ddPollInterval);

            btnAdd = new FlatRectButton();
            btnAdd.Text = Strings.BtnAdd;
            btnAdd.Location = new Point(16, 306);
            btnAdd.Size = new Size(98, 34);
            btnAdd.BackColor = AppTheme.SecondaryBtnBg;
            btnAdd.ForeColor = AppTheme.SecondaryBtnText;
            btnAdd.DrawBorder = true;
            btnAdd.Click += BtnAdd_Click;
            tip.SetToolTip(btnAdd, Strings.TipAddPrinter);
            this.Controls.Add(btnAdd);

            btnDelete = new FlatRectButton();
            btnDelete.Text = Strings.BtnDelete;
            btnDelete.Location = new Point(122, 306);
            btnDelete.Size = new Size(104, 34);
            btnDelete.BackColor = AppTheme.AccentRed;
            btnDelete.ForeColor = Color.White;
            btnDelete.Click += BtnDelete_Click;
            tip.SetToolTip(btnDelete, Strings.TipDeletePrinter);
            this.Controls.Add(btnDelete);

            btnSaveItem = new FlatRectButton();
            btnSaveItem.Text = Strings.BtnSavePrinter;
            btnSaveItem.Location = new Point(240, 306);
            btnSaveItem.Size = new Size(144, 34);
            btnSaveItem.BackColor = AppTheme.AccentBlue;
            btnSaveItem.ForeColor = Color.White;
            btnSaveItem.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnSaveItem.Click += BtnSaveItem_Click;
            tip.SetToolTip(btnSaveItem, Strings.TipSavePrinter);
            this.Controls.Add(btnSaveItem);

            FlatRectButton btnClose = new FlatRectButton();
            btnClose.Text = Strings.BtnClose;
            btnClose.Location = new Point(392, 306);
            btnClose.Size = new Size(108, 34);
            btnClose.BackColor = AppTheme.SecondaryBtnBg;
            btnClose.ForeColor = AppTheme.SecondaryBtnText;
            btnClose.DrawBorder = true;
            btnClose.Click += delegate { this.DialogResult = DialogResult.OK; this.Close(); };
            this.Controls.Add(btnClose);
        }

        private void AddLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(260, 20);
            l.ForeColor = AppTheme.TextPrimary;
            this.Controls.Add(l);
        }

        private TextBox AddTextBox(int x, int y, int w)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y);
            tb.Size = new Size(w, 24);
            tb.BackColor = AppTheme.InputBg;
            tb.ForeColor = AppTheme.TextPrimary;
            tb.BorderStyle = BorderStyle.FixedSingle;
            this.Controls.Add(tb);
            return tb;
        }

        private void RefreshList(int selectIndex)
        {
            lstPrinters.Items.Clear();
            for (int i = 0; i < store.Printers.Count; i++) lstPrinters.Items.Add(store.Printers[i]);

            if (selectIndex >= 0 && selectIndex < lstPrinters.Items.Count) lstPrinters.SelectedIndex = selectIndex;
            else if (lstPrinters.Items.Count > 0) lstPrinters.SelectedIndex = 0;
            else ClearFields();

            btnAdd.Enabled = (store.Printers.Count < PrinterStorage.MaxPrinters);
            btnDelete.Enabled = (lstPrinters.SelectedItem != null);
        }

        private void ClearFields()
        {
            txtName.Text = string.Empty;
            txtIp.Text = string.Empty;
            txtSerial.Text = string.Empty;
            txtCheckCode.Text = string.Empty;
            ddPollInterval.SelectedIndex = 0;
        }

        private void LstPrinters_SelectedIndexChanged(object sender, EventArgs e)
        {
            PrinterConfig p = lstPrinters.SelectedItem as PrinterConfig;
            btnDelete.Enabled = (p != null);
            if (p != null)
            {
                txtName.Text = p.Name ?? string.Empty;
                txtIp.Text = p.IpAddress ?? string.Empty;
                txtSerial.Text = p.SerialNumber ?? string.Empty;
                txtCheckCode.Text = p.CheckCode ?? string.Empty;

                if (p.PollIntervalSeconds == 300) ddPollInterval.SelectedIndex = 2;
                else if (p.PollIntervalSeconds == 60) ddPollInterval.SelectedIndex = 1;
                else ddPollInterval.SelectedIndex = 0;
            }
        }

        private void BtnAdd_Click(object sender, EventArgs e)
        {
            if (store.Printers.Count >= PrinterStorage.MaxPrinters) return;
            PrinterConfig np = new PrinterConfig();
            np.Name = "FlashForge " + (store.Printers.Count + 1);
            np.IpAddress = "192.168.1.100";
            np.PollIntervalSeconds = 15;
            store.Printers.Add(np);
            RefreshList(store.Printers.Count - 1);
        }

        private void BtnSaveItem_Click(object sender, EventArgs e)
        {
            PrinterConfig p = lstPrinters.SelectedItem as PrinterConfig;
            if (p == null)
            {
                if (store.Printers.Count >= PrinterStorage.MaxPrinters) return;
                p = new PrinterConfig();
                store.Printers.Add(p);
            }

            string ip = txtIp.Text.Trim();
            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed))
            {
                MessageBox.Show(Strings.MsgInvalidIp, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            p.Name = txtName.Text.Trim();
            p.IpAddress = ip;
            p.SerialNumber = txtSerial.Text.Trim();
            p.CheckCode = txtCheckCode.Text.Trim();

            if (ddPollInterval.SelectedIndex == 2) p.PollIntervalSeconds = 300;
            else if (ddPollInterval.SelectedIndex == 1) p.PollIntervalSeconds = 60;
            else p.PollIntervalSeconds = 15;

            int idx = store.Printers.IndexOf(p);
            RefreshList(idx);

            // Test printer connection & credentials asynchronously
            PrinterConfig snapshot = new PrinterConfig
            {
                Id = p.Id,
                Name = p.Name,
                IpAddress = p.IpAddress,
                SerialNumber = p.SerialNumber,
                CheckCode = p.CheckCode,
                PollIntervalSeconds = p.PollIntervalSeconds
            };

            btnSaveItem.Enabled = false;
            btnSaveItem.Text = Strings.BtnTestingPrinter;

            ThreadPool.QueueUserWorkItem(delegate
            {
                PrinterTestResult testRes = FlashForgeClient.TestPrinterConnection(snapshot);
                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    this.BeginInvoke(new Action(delegate
                    {
                        btnSaveItem.Enabled = true;
                        btnSaveItem.Text = Strings.BtnSavePrinter;

                        if (testRes.Ok)
                        {
                            if (string.IsNullOrEmpty(p.Name) && !string.IsNullOrEmpty(testRes.DetectedName))
                            {
                                p.Name = testRes.DetectedName;
                                RefreshList(store.Printers.IndexOf(p));
                            }
                            SystemSounds.Asterisk.Play();
                            MessageBox.Show(
                                testRes.UserMessage,
                                Strings.TitlePrinterTestOk,
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else
                        {
                            SystemSounds.Hand.Play();
                            MessageBox.Show(
                                testRes.UserMessage,
                                Strings.TitlePrinterTestError,
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
                        }
                    }));
                }
            });
        }

        private void BtnDelete_Click(object sender, EventArgs e)
        {
            PrinterConfig p = lstPrinters.SelectedItem as PrinterConfig;
            if (p == null) return;

            if (!string.IsNullOrEmpty(p.IpAddress))
            {
                DialogResult dr = MessageBox.Show(
                    string.Format(Strings.MsgConfirmDeletePrinter, p.ToString()),
                    Strings.PrintersWindowTitle,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (dr != DialogResult.Yes) return;
            }

            store.Printers.Remove(p);
            RefreshList(0);
        }
    }

    // ========================================================================
    // Settings Dialog (Theme + G-Code Converter Card + GitHub Updates Card)
    // ========================================================================
    internal class SettingsForm : Form
    {
        private ThemedDropdown ddTheme;
        private CheckBox chkEnablePurgeFix;
        private CheckBox chkEnableArcFix;
        private NumericUpDown numShiftMm;
        private Label lblShiftHint;
        private CheckBox chkAutoUpdates;
        private FlatRectButton btnCheckUpdate;
        private AppSettings settings;

        public SettingsForm(Icon parentIcon)
        {
            settings = AppSettings.Load();
            InitializeUI(parentIcon);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
        }

        private void InitializeUI(Icon parentIcon)
        {
            this.Text = Strings.SettingsWindowTitle;
            this.ClientSize = new Size(456, 514);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = AppTheme.WindowBg;
            this.ForeColor = AppTheme.TextPrimary;
            if (parentIcon != null) this.Icon = parentIcon;

            ToolTip toolTip = new ToolTip();
            toolTip.AutoPopDelay = 12000;
            toolTip.InitialDelay = 250;

            // Theme selector
            Label lblTheme = new Label();
            lblTheme.Text = Strings.SettingsThemeLabel;
            lblTheme.Location = new Point(20, 16);
            lblTheme.Size = new Size(210, 24);
            lblTheme.ForeColor = AppTheme.TextPrimary;
            lblTheme.TextAlign = ContentAlignment.MiddleLeft;
            this.Controls.Add(lblTheme);

            ddTheme = new ThemedDropdown();
            ddTheme.Location = new Point(236, 15);
            ddTheme.Size = new Size(200, 26);
            int themeIdx = 0;
            if (string.Equals(settings.ThemeMode, "dark", StringComparison.OrdinalIgnoreCase)) themeIdx = 1;
            else if (string.Equals(settings.ThemeMode, "light", StringComparison.OrdinalIgnoreCase)) themeIdx = 2;
            ddTheme.SetItems(new string[] { Strings.ThemeSystem, Strings.ThemeDark, Strings.ThemeLight }, themeIdx);
            toolTip.SetToolTip(ddTheme, Strings.TipThemeSelect);
            this.Controls.Add(ddTheme);

            // Card 1: G-Code Converter Settings
            CardPanel cardConverter = new CardPanel();
            cardConverter.Location = new Point(20, 52);
            cardConverter.Size = new Size(416, 186);

            Label lblConvHeader = new Label();
            lblConvHeader.Text = Strings.SettingsConverterCardTitle;
            lblConvHeader.Location = new Point(14, 10);
            lblConvHeader.Size = new Size(380, 20);
            lblConvHeader.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            lblConvHeader.ForeColor = AppTheme.TextPrimary;
            lblConvHeader.BackColor = Color.Transparent;
            cardConverter.Controls.Add(lblConvHeader);

            chkEnablePurgeFix = new CheckBox();
            chkEnablePurgeFix.Text = Strings.SettingsEnablePurgeFix;
            chkEnablePurgeFix.Location = new Point(14, 36);
            chkEnablePurgeFix.Size = new Size(354, 22);
            chkEnablePurgeFix.ForeColor = AppTheme.TextPrimary;
            chkEnablePurgeFix.BackColor = Color.Transparent;
            chkEnablePurgeFix.Checked = settings.EnablePurgeFix;
            chkEnablePurgeFix.CheckedChanged += delegate { numShiftMm.Enabled = chkEnablePurgeFix.Checked; };
            toolTip.SetToolTip(chkEnablePurgeFix, Strings.SettingsPurgeTooltip);
            cardConverter.Controls.Add(chkEnablePurgeFix);

            FlatRectButton btnInfo = new FlatRectButton();
            btnInfo.Text = "?";
            btnInfo.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btnInfo.Size = new Size(26, 24);
            btnInfo.Location = new Point(376, 35);
            btnInfo.BackColor = AppTheme.SecondaryBtnBg;
            btnInfo.ForeColor = AppTheme.SecondaryBtnText;
            btnInfo.DrawBorder = true;
            btnInfo.Cursor = Cursors.Help;
            toolTip.SetToolTip(btnInfo, Strings.SettingsPurgeTooltip);
            btnInfo.Click += delegate { MessageBox.Show(Strings.SettingsPurgeTooltip, Strings.SettingsWindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information); };
            cardConverter.Controls.Add(btnInfo);

            Label lblShift = new Label();
            lblShift.Text = Strings.SettingsShiftLabel;
            lblShift.Location = new Point(14, 68);
            lblShift.Size = new Size(284, 24);
            lblShift.ForeColor = AppTheme.TextPrimary;
            lblShift.BackColor = Color.Transparent;
            lblShift.TextAlign = ContentAlignment.MiddleLeft;
            cardConverter.Controls.Add(lblShift);

            numShiftMm = new NumericUpDown();
            numShiftMm.Location = new Point(304, 67);
            numShiftMm.Size = new Size(98, 26);
            numShiftMm.DecimalPlaces = 1;
            numShiftMm.Increment = 0.5m;
            numShiftMm.Minimum = 0.0m;
            numShiftMm.Maximum = 30.0m;
            numShiftMm.Value = settings.PurgeShiftMm;
            numShiftMm.Enabled = settings.EnablePurgeFix;
            numShiftMm.BackColor = AppTheme.InputBg;
            numShiftMm.ForeColor = AppTheme.TextPrimary;
            numShiftMm.ValueChanged += delegate { UpdateHintLabel(); };
            toolTip.SetToolTip(numShiftMm, Strings.TipShiftInput);
            cardConverter.Controls.Add(numShiftMm);

            lblShiftHint = new Label();
            lblShiftHint.Location = new Point(14, 98);
            lblShiftHint.Size = new Size(388, 38);
            lblShiftHint.ForeColor = AppTheme.TextMuted;
            lblShiftHint.BackColor = Color.Transparent;
            lblShiftHint.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            cardConverter.Controls.Add(lblShiftHint);
            UpdateHintLabel();

            chkEnableArcFix = new CheckBox();
            chkEnableArcFix.Text = Strings.SettingsEnableArcFix;
            chkEnableArcFix.Location = new Point(14, 146);
            chkEnableArcFix.Size = new Size(354, 22);
            chkEnableArcFix.ForeColor = AppTheme.TextPrimary;
            chkEnableArcFix.BackColor = Color.Transparent;
            chkEnableArcFix.Checked = settings.EnableArcFix;
            toolTip.SetToolTip(chkEnableArcFix, Strings.SettingsArcTooltip);
            cardConverter.Controls.Add(chkEnableArcFix);

            FlatRectButton btnArcInfo = new FlatRectButton();
            btnArcInfo.Text = "?";
            btnArcInfo.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btnArcInfo.Size = new Size(26, 24);
            btnArcInfo.Location = new Point(376, 145);
            btnArcInfo.BackColor = AppTheme.SecondaryBtnBg;
            btnArcInfo.ForeColor = AppTheme.SecondaryBtnText;
            btnArcInfo.DrawBorder = true;
            btnArcInfo.Cursor = Cursors.Help;
            toolTip.SetToolTip(btnArcInfo, Strings.SettingsArcTooltip);
            btnArcInfo.Click += delegate { MessageBox.Show(Strings.SettingsArcTooltip, Strings.SettingsWindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information); };
            cardConverter.Controls.Add(btnArcInfo);

            this.Controls.Add(cardConverter);

            // Card 2: GitHub Updates & Author
            CardPanel cardUpdates = new CardPanel();
            cardUpdates.Location = new Point(20, 248);
            cardUpdates.Size = new Size(416, 202);

            chkAutoUpdates = new CheckBox();
            chkAutoUpdates.Text = Strings.SettingsAutoUpdates;
            chkAutoUpdates.Location = new Point(14, 12);
            chkAutoUpdates.Size = new Size(388, 22);
            chkAutoUpdates.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            chkAutoUpdates.ForeColor = AppTheme.TextPrimary;
            chkAutoUpdates.BackColor = Color.Transparent;
            chkAutoUpdates.Checked = settings.AutoCheckUpdates;
            toolTip.SetToolTip(chkAutoUpdates, Strings.TipAutoUpdates);
            cardUpdates.Controls.Add(chkAutoUpdates);

            Label lblVersion = new Label();
            lblVersion.Text = string.Format("{0}: v{1}", Strings.LblCurrentVersionPrefix, GitHubUpdater.CurrentVersion);
            lblVersion.Location = new Point(32, 36);
            lblVersion.Size = new Size(350, 18);
            lblVersion.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblVersion.ForeColor = AppTheme.TextMuted;
            lblVersion.BackColor = Color.Transparent;
            cardUpdates.Controls.Add(lblVersion);

            btnCheckUpdate = new FlatRectButton();
            btnCheckUpdate.Text = Strings.BtnCheckUpdate;
            btnCheckUpdate.Location = new Point(14, 62);
            btnCheckUpdate.Size = new Size(388, 36);
            btnCheckUpdate.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnCheckUpdate.BackColor = AppTheme.SecondaryBtnBg;
            btnCheckUpdate.ForeColor = AppTheme.SecondaryBtnText;
            btnCheckUpdate.DrawBorder = true;
            btnCheckUpdate.Click += BtnCheckUpdate_Click;
            toolTip.SetToolTip(btnCheckUpdate, Strings.TipCheckUpdateBtn);
            cardUpdates.Controls.Add(btnCheckUpdate);

            FlatRectButton btnOpenGithub = new FlatRectButton();
            btnOpenGithub.Text = Strings.BtnOpenProjectPage;
            btnOpenGithub.Location = new Point(14, 106);
            btnOpenGithub.Size = new Size(388, 36);
            btnOpenGithub.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnOpenGithub.BackColor = AppTheme.SecondaryBtnBg;
            btnOpenGithub.ForeColor = AppTheme.SecondaryBtnText;
            btnOpenGithub.DrawBorder = true;
            btnOpenGithub.Click += delegate { GitHubUpdater.OpenUrl(GitHubUpdater.ProjectUrl); };
            toolTip.SetToolTip(btnOpenGithub, GitHubUpdater.ProjectUrl);
            cardUpdates.Controls.Add(btnOpenGithub);

            FlatRectButton btnContact = new FlatRectButton();
            btnContact.Text = Strings.BtnContactAuthor;
            btnContact.Location = new Point(14, 150);
            btnContact.Size = new Size(388, 36);
            btnContact.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnContact.BackColor = AppTheme.SecondaryBtnBg;
            btnContact.ForeColor = AppTheme.SecondaryBtnText;
            btnContact.DrawBorder = true;
            btnContact.Click += delegate { GitHubUpdater.OpenUrl(GitHubUpdater.AuthorEmailUrl); };
            toolTip.SetToolTip(btnContact, GitHubUpdater.AuthorEmailUrl);
            cardUpdates.Controls.Add(btnContact);

            this.Controls.Add(cardUpdates);

            // Save & Cancel
            FlatRectButton btnSave = new FlatRectButton();
            btnSave.Text = Strings.BtnSave;
            btnSave.Size = new Size(104, 34);
            btnSave.Location = new Point(220, 464);
            btnSave.BackColor = AppTheme.AccentBlue;
            btnSave.ForeColor = Color.White;
            btnSave.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnSave.Click += delegate
            {
                if (ddTheme.SelectedIndex == 1) settings.ThemeMode = "dark";
                else if (ddTheme.SelectedIndex == 2) settings.ThemeMode = "light";
                else settings.ThemeMode = "system";

                settings.EnablePurgeFix = chkEnablePurgeFix.Checked;
                settings.PurgeShiftMm = numShiftMm.Value;
                settings.EnableArcFix = chkEnableArcFix.Checked;
                settings.AutoCheckUpdates = chkAutoUpdates.Checked;
                settings.Save();
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnSave);

            FlatRectButton btnCancel = new FlatRectButton();
            btnCancel.Text = Strings.BtnCancel;
            btnCancel.Size = new Size(104, 34);
            btnCancel.Location = new Point(332, 464);
            btnCancel.BackColor = AppTheme.SecondaryBtnBg;
            btnCancel.ForeColor = AppTheme.SecondaryBtnText;
            btnCancel.DrawBorder = true;
            btnCancel.Click += delegate { this.DialogResult = DialogResult.Cancel; this.Close(); };
            this.Controls.Add(btnCancel);

            this.AcceptButton = btnSave;
            this.CancelButton = btnCancel;
        }

        private void BtnCheckUpdate_Click(object sender, EventArgs e)
        {
            btnCheckUpdate.Enabled = false;
            btnCheckUpdate.Text = Strings.MsgCheckingUpdates;

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = GitHubUpdater.CheckForUpdates();
                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    this.BeginInvoke(new Action(delegate
                    {
                        btnCheckUpdate.Enabled = true;
                        btnCheckUpdate.Text = Strings.BtnCheckUpdate;

                        if (!res.Ok)
                        {
                            MessageBox.Show(
                                string.Format(Strings.MsgUpdateCheckFailed, res.ErrorMessage),
                                Strings.TitleUpdateCheck,
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
                        }
                        else if (res.HasUpdate)
                        {
                            DialogResult dr = MessageBox.Show(
                                string.Format(Strings.MsgUpdateAvailableFormat, res.LatestVersion, GitHubUpdater.CurrentVersion),
                                Strings.TitleUpdateCheck,
                                MessageBoxButtons.YesNo,
                                MessageBoxIcon.Information);
                            if (dr == DialogResult.Yes)
                            {
                                GitHubUpdater.OpenUrl(res.ReleaseUrl);
                            }
                        }
                        else
                        {
                            MessageBox.Show(
                                string.Format(Strings.MsgUpToDateFormat, GitHubUpdater.CurrentVersion),
                                Strings.TitleUpdateCheck,
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                    }));
                }
            });
        }

        private void UpdateHintLabel()
        {
            decimal resultingCoord = 110.0m - numShiftMm.Value;
            lblShiftHint.Text = string.Format(Strings.SettingsShiftHintFormat, resultingCoord.ToString("0.#", CultureInfo.InvariantCulture));
        }
    }

    // ========================================================================
    // Model Thumbnail Preview Dialog (640x480 on Black Background)
    // ========================================================================
    internal class PreviewForm : Form
    {
        private PictureBox pictureBox;

        public PreviewForm(byte[] imageBytes, string fileName, Icon parentIcon)
        {
            this.Text = string.Format("{0} — {1}", Strings.BtnPreview, fileName ?? string.Empty);
            this.ClientSize = new Size(640, 480);
            this.MinimumSize = new Size(320, 240);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.Black;
            if (parentIcon != null) this.Icon = parentIcon;

            pictureBox = new PictureBox();
            pictureBox.Dock = DockStyle.Fill;
            pictureBox.BackColor = Color.Black;
            pictureBox.SizeMode = PictureBoxSizeMode.Zoom;
            this.Controls.Add(pictureBox);

            try
            {
                using (MemoryStream ms = new MemoryStream(imageBytes))
                {
                    pictureBox.Image = new Bitmap(ms);
                }
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (pictureBox != null && pictureBox.Image != null)
            {
                pictureBox.Image.Dispose();
                pictureBox.Image = null;
            }
            base.OnFormClosed(e);
        }
    }

    // ========================================================================
    // System Browser Helper for Live MJPEG Camera Popup (Edge / Chrome --app)
    // ========================================================================
    internal static class CameraBrowserHelper
    {
        private static bool initialized;
        private static string cachedBrowserPath;

        public static string FindSupportedBrowser()
        {
            if (initialized) return cachedBrowserPath;
            initialized = true;

            string[] candidates = new string[]
            {
                // Microsoft Edge (preinstalled on Windows 10 / 11)
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                // Google Chrome
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!string.IsNullOrEmpty(candidates[i]) && File.Exists(candidates[i]))
                {
                    cachedBrowserPath = candidates[i];
                    return cachedBrowserPath;
                }
            }

            // Fallback: check Windows Registry App Paths for msedge.exe and chrome.exe
            string[] regNames = new string[] { "msedge.exe", "chrome.exe" };
            for (int i = 0; i < regNames.Length; i++)
            {
                string regPath = TryGetAppPathFromRegistry(regNames[i]);
                if (!string.IsNullOrEmpty(regPath) && File.Exists(regPath))
                {
                    cachedBrowserPath = regPath;
                    return cachedBrowserPath;
                }
            }

            cachedBrowserPath = null;
            return null;
        }

        private static string TryGetAppPathFromRegistry(string exeName)
        {
            string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(subKey, false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(string.Empty);
                        if (val != null) return val.ToString().Trim('"', ' ');
                    }
                }
            }
            catch { }
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(string.Empty);
                        if (val != null) return val.ToString().Trim('"', ' ');
                    }
                }
            }
            catch { }
            return null;
        }

        public static bool IsAvailable()
        {
            return !string.IsNullOrEmpty(FindSupportedBrowser());
        }

        public static bool OpenCameraPopup(string mjpegUrl)
        {
            string browserPath = FindSupportedBrowser();
            if (string.IsNullOrEmpty(browserPath) || string.IsNullOrEmpty(mjpegUrl)) return false;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = browserPath;
                psi.Arguments = string.Format("--app=\"{0}\" --window-size=640,480", mjpegUrl);
                psi.UseShellExecute = false;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    // ========================================================================
    // Debug Information Viewer Dialog (Built-in WebBrowser + Copy + Save)
    // ========================================================================
    internal class DebugInfoForm : Form
    {
        private WebBrowser browser;
        private string reportHtml;
        private string reportClipboardText;
        private DateTime generatedAt;

        public DebugInfoForm(Icon parentIcon)
        {
            reportHtml = DebugStore.BuildReportHtml(out reportClipboardText, out generatedAt);

            int maxH = Screen.PrimaryScreen.WorkingArea.Height - 60;
            this.Text = Strings.TitleDebugWindow;
            this.ClientSize = new Size(720, Math.Min(580, Math.Max(420, maxH)));
            this.MinimumSize = new Size(520, 380);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = AppTheme.WindowBg;
            this.ForeColor = AppTheme.TextPrimary;
            if (parentIcon != null) this.Icon = parentIcon;

            browser = new WebBrowser();
            browser.Dock = DockStyle.Fill;
            browser.IsWebBrowserContextMenuEnabled = true;
            browser.AllowWebBrowserDrop = false;
            browser.Navigating += delegate(object s, WebBrowserNavigatingEventArgs e)
            {
                if (e.Url != null && string.Equals(e.Url.Scheme, "app", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    if (string.Equals(e.Url.Host, "copyraw", StringComparison.OrdinalIgnoreCase))
                    {
                        string pid = Uri.UnescapeDataString((e.Url.AbsolutePath ?? string.Empty).Trim('/'));
                        PrinterDebugRecord rec = DebugStore.Get(pid);
                        if (rec != null && !string.IsNullOrEmpty(rec.RawPayload))
                        {
                            try
                            {
                                Clipboard.SetText(rec.RawPayload);
                                SystemSounds.Asterisk.Play();
                                MessageBox.Show(
                                    string.Format(Strings.MsgRawJsonCopiedFormat, rec.PrinterName),
                                    Strings.TitleDebugWindow,
                                    MessageBoxButtons.OK,
                                    MessageBoxIcon.Information);
                            }
                            catch (Exception ex)
                            {
                                SystemSounds.Hand.Play();
                                MessageBox.Show(ex.Message, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                        }
                    }
                }
            };
            browser.DocumentText = reportHtml;

            Panel bottomPanel = new Panel();
            bottomPanel.Dock = DockStyle.Bottom;
            bottomPanel.Height = 52;
            bottomPanel.BackColor = AppTheme.WindowBg;

            FlatRectButton btnCopy = new FlatRectButton();
            btnCopy.Text = Strings.BtnCopy;
            btnCopy.Size = new Size(124, 32);
            btnCopy.Location = new Point(14, 10);
            btnCopy.BackColor = AppTheme.SecondaryBtnBg;
            btnCopy.ForeColor = AppTheme.SecondaryBtnText;
            btnCopy.DrawBorder = true;
            btnCopy.Click += delegate
            {
                try
                {
                    if (!string.IsNullOrEmpty(reportClipboardText))
                    {
                        Clipboard.SetText(reportClipboardText);
                    }
                    SystemSounds.Asterisk.Play();
                    MessageBox.Show(Strings.MsgDebugCopied, Strings.TitleDebugWindow, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    SystemSounds.Hand.Play();
                    MessageBox.Show(ex.Message, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            FlatRectButton btnSave = new FlatRectButton();
            btnSave.Text = Strings.BtnSave;
            btnSave.Size = new Size(124, 32);
            btnSave.Location = new Point(146, 10);
            btnSave.BackColor = AppTheme.AccentBlue;
            btnSave.ForeColor = Color.White;
            btnSave.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnSave.Click += delegate
            {
                try
                {
                    string savedPath = DebugStore.SaveHtmlToAppFolder(reportHtml, generatedAt);
                    SystemSounds.Asterisk.Play();
                    using (DebugSavedDialog dlg = new DebugSavedDialog(savedPath, this.Icon))
                    {
                        dlg.ShowDialog(this);
                    }
                }
                catch (Exception ex)
                {
                    SystemSounds.Hand.Play();
                    MessageBox.Show(ex.Message, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            FlatRectButton btnClose = new FlatRectButton();
            btnClose.Text = Strings.BtnClose;
            btnClose.Size = new Size(100, 32);
            btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnClose.Location = new Point(bottomPanel.Width - 114, 10);
            btnClose.BackColor = AppTheme.SecondaryBtnBg;
            btnClose.ForeColor = AppTheme.SecondaryBtnText;
            btnClose.DrawBorder = true;
            btnClose.Click += delegate { this.Close(); };

            bottomPanel.Controls.Add(btnCopy);
            bottomPanel.Controls.Add(btnSave);
            bottomPanel.Controls.Add(btnClose);

            this.Controls.Add(browser);
            this.Controls.Add(bottomPanel);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
        }
    }

    internal class DebugSavedDialog : Form
    {
        public DebugSavedDialog(string savedFilePath, Icon parentIcon)
        {
            string folder = Path.GetDirectoryName(savedFilePath) ?? AppDomain.CurrentDomain.BaseDirectory;
            string fileName = Path.GetFileName(savedFilePath);

            this.Text = Strings.TitleDebugWindow;
            this.ClientSize = new Size(460, 176);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = AppTheme.WindowBg;
            this.ForeColor = AppTheme.TextPrimary;
            if (parentIcon != null) this.Icon = parentIcon;

            Label lblMsg = new Label();
            lblMsg.Location = new Point(18, 16);
            lblMsg.Size = new Size(424, 96);
            lblMsg.ForeColor = AppTheme.TextPrimary;
            lblMsg.Text = string.Format(Strings.MsgDebugSavedToFolderFormat, fileName, folder);
            this.Controls.Add(lblMsg);

            FlatRectButton btnOpenFolder = new FlatRectButton();
            btnOpenFolder.Text = Strings.BtnOpenFolder;
            btnOpenFolder.Size = new Size(156, 34);
            btnOpenFolder.Location = new Point(18, 124);
            btnOpenFolder.BackColor = AppTheme.AccentBlue;
            btnOpenFolder.ForeColor = Color.White;
            btnOpenFolder.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnOpenFolder.Click += delegate
            {
                try
                {
                    Process.Start("explorer.exe", "/select,\"" + savedFilePath + "\"");
                }
                catch
                {
                    try { Process.Start("explorer.exe", "\"" + folder + "\""); } catch { }
                }
            };
            this.Controls.Add(btnOpenFolder);

            FlatRectButton btnOk = new FlatRectButton();
            btnOk.Text = "OK";
            btnOk.Size = new Size(96, 34);
            btnOk.Location = new Point(346, 124);
            btnOk.BackColor = AppTheme.SecondaryBtnBg;
            btnOk.ForeColor = AppTheme.SecondaryBtnText;
            btnOk.DrawBorder = true;
            btnOk.Click += delegate { this.Close(); };
            this.Controls.Add(btnOk);

            this.AcceptButton = btnOk;
            this.CancelButton = btnOk;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
        }
    }

    // ========================================================================
    // Embedded Bilingual Help Window (External Links Open in Default Browser/Mail)
    // ========================================================================
    internal class HelpForm : Form
    {
        private WebBrowser browser;
        private FlatRectButton langToggleButton;
        private FlatRectButton closeButton;
        private bool showRussian;

        public HelpForm(Icon parentIcon)
        {
            showRussian = Program.IsRussian;
            int maxH = Screen.PrimaryScreen.WorkingArea.Height - 60;
            this.ClientSize = new Size(660, Math.Min(560, Math.Max(420, maxH)));
            this.MinimumSize = new Size(500, 380);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = AppTheme.WindowBg;
            this.ForeColor = AppTheme.TextPrimary;
            if (parentIcon != null) this.Icon = parentIcon;

            browser = new WebBrowser();
            browser.Dock = DockStyle.Fill;
            browser.IsWebBrowserContextMenuEnabled = true;
            browser.AllowWebBrowserDrop = false;
            browser.Navigating += delegate(object s, WebBrowserNavigatingEventArgs e)
            {
                if (e.Url != null)
                {
                    string scheme = e.Url.Scheme.ToLowerInvariant();
                    if (scheme == "http" || scheme == "https" || scheme == "mailto")
                    {
                        e.Cancel = true;
                        GitHubUpdater.OpenUrl(e.Url.AbsoluteUri);
                    }
                }
            };

            Panel bottomPanel = new Panel();
            bottomPanel.Dock = DockStyle.Bottom;
            bottomPanel.Height = 52;
            bottomPanel.BackColor = AppTheme.WindowBg;

            langToggleButton = new FlatRectButton();
            langToggleButton.Size = new Size(148, 32);
            langToggleButton.Location = new Point(14, 10);
            langToggleButton.BackColor = AppTheme.SecondaryBtnBg;
            langToggleButton.ForeColor = AppTheme.SecondaryBtnText;
            langToggleButton.DrawBorder = true;
            langToggleButton.Click += delegate { showRussian = !showRussian; UpdateContent(); };

            FlatRectButton btnDebugInfo = new FlatRectButton();
            btnDebugInfo.Text = Strings.BtnDebugInfo;
            btnDebugInfo.Size = new Size(156, 32);
            btnDebugInfo.Location = new Point(170, 10);
            btnDebugInfo.BackColor = AppTheme.SecondaryBtnBg;
            btnDebugInfo.ForeColor = AppTheme.SecondaryBtnText;
            btnDebugInfo.DrawBorder = true;
            btnDebugInfo.Click += delegate
            {
                using (DebugInfoForm dbgForm = new DebugInfoForm(this.Icon))
                {
                    dbgForm.ShowDialog(this);
                }
            };
            bottomPanel.Controls.Add(btnDebugInfo);

            closeButton = new FlatRectButton();
            closeButton.Size = new Size(100, 32);
            closeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            closeButton.Location = new Point(bottomPanel.Width - 114, 10);
            closeButton.BackColor = AppTheme.AccentBlue;
            closeButton.ForeColor = Color.White;
            closeButton.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            closeButton.Click += delegate { this.Close(); };

            bottomPanel.Controls.Add(langToggleButton);
            bottomPanel.Controls.Add(closeButton);

            this.Controls.Add(browser);
            this.Controls.Add(bottomPanel);
            UpdateContent();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.ApplyTitleBarTheme(this);
        }

        private void UpdateContent()
        {
            this.Text = showRussian ? "Помощь — Flash Decompiler v3.0" : "Help — Flash Decompiler v3.0";
            langToggleButton.Text = showRussian ? "Switch to English" : "На русском";
            closeButton.Text = showRussian ? "Закрыть" : "Close";
            browser.DocumentText = Strings.BuildHelpHtml(showRussian, AppTheme.IsDark);
        }
    }

    // ========================================================================
    // Windows Stock Icon Helper
    // ========================================================================
    internal static class SystemIconHelper
    {
        private const uint SIID_PRINTER = 16;
        private const uint SHGSI_ICON = 0x000000100;
        private const uint SHGSI_LARGEICON = 0x000000000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHSTOCKICONINFO
        {
            public uint cbSize;
            public IntPtr hIcon;
            public int iSysIconIndex;
            public int iIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szPath;
        }

        private const int WM_SETICON = 0x0080;
        private const int ICON_SMALL = 0;
        private const int ICON_BIG = 1;

        [DllImport("shell32.dll", SetLastError = false)]
        private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon GetEmbeddedExeIcon()
        {
            try
            {
                IntPtr[] largeIcons = new IntPtr[1];
                IntPtr[] smallIcons = new IntPtr[1];
                uint count = ExtractIconEx(Application.ExecutablePath, 0, largeIcons, smallIcons, 1);
                if (count > 0)
                {
                    IntPtr hPick = smallIcons[0] != IntPtr.Zero ? smallIcons[0] : largeIcons[0];
                    Icon cloned = hPick != IntPtr.Zero ? (Icon)Icon.FromHandle(hPick).Clone() : null;
                    if (largeIcons[0] != IntPtr.Zero) DestroyIcon(largeIcons[0]);
                    if (smallIcons[0] != IntPtr.Zero) DestroyIcon(smallIcons[0]);
                    return cloned;
                }
            }
            catch { }
            return null;
        }

        public static void ApplyEmbeddedExeIcons(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;
            try
            {
                IntPtr[] largeIcons = new IntPtr[1];
                IntPtr[] smallIcons = new IntPtr[1];
                uint count = ExtractIconEx(Application.ExecutablePath, 0, largeIcons, smallIcons, 1);
                if (count > 0)
                {
                    if (smallIcons[0] != IntPtr.Zero)
                        SendMessage(form.Handle, WM_SETICON, new IntPtr(ICON_SMALL), smallIcons[0]);
                    if (largeIcons[0] != IntPtr.Zero)
                        SendMessage(form.Handle, WM_SETICON, new IntPtr(ICON_BIG), largeIcons[0]);
                }
            }
            catch { }
        }

        public static Icon GetPrinterIcon()
        {
            try
            {
                SHSTOCKICONINFO sii = new SHSTOCKICONINFO();
                sii.cbSize = (uint)Marshal.SizeOf(typeof(SHSTOCKICONINFO));
                int hr = SHGetStockIconInfo(SIID_PRINTER, SHGSI_ICON | SHGSI_LARGEICON, ref sii);
                if (hr == 0 && sii.hIcon != IntPtr.Zero)
                {
                    Icon cloned = (Icon)Icon.FromHandle(sii.hIcon).Clone();
                    DestroyIcon(sii.hIcon);
                    return cloned;
                }
            }
            catch { }
            return null;
        }
    }

    // ========================================================================
    // Bilingual Localization Strings (With Mnemonics & Screen-Reader Tooltips)
    // ========================================================================
    internal static class Strings
    {
        public static string AppTitle { get { return Program.IsRussian ? "Flash Decompiler v3.0 — Конвертер и LAN-печать" : "Flash Decompiler v3.0 — Converter & LAN Print"; } }
        public static string MenuPrinters { get { return Program.IsRussian ? "&Принтеры" : "&Printers"; } }
        public static string MenuSettings { get { return Program.IsRussian ? "&Настройки" : "&Settings"; } }
        public static string MenuHelp { get { return Program.IsRussian ? "П&омощь (?)" : "&Help (?)"; } }
        public static string PromptAddPrinter { get { return Program.IsRussian ? "Добавьте принтер" : "Add a printer"; } }
        public static string BtnRefresh { get { return Program.IsRussian ? "Обновить" : "Refresh"; } }
        public static string BtnConvert { get { return Program.IsRussian ? "Конвертировать" : "Convert"; } }
        public static string BtnCamera { get { return Program.IsRussian ? "Камера" : "Camera"; } }
        public static string BtnPreview { get { return Program.IsRussian ? "Просмотр" : "Preview"; } }
        public static string BtnPrint { get { return Program.IsRussian ? "Печать  ▶" : "Print  ▶"; } }
        public static string BtnPause { get { return Program.IsRussian ? "Пауза" : "Pause"; } }
        public static string BtnResume { get { return Program.IsRussian ? "Продолжить" : "Resume"; } }
        public static string BtnStop { get { return Program.IsRussian ? "Стоп" : "Stop"; } }
        public static string ChkPrintNow { get { return Program.IsRussian ? "Сразу начать печать" : "Start print immediately"; } }
        public static string ChkLeveling { get { return Program.IsRussian ? "Калибровка стола" : "Bed leveling"; } }
        public static string TooltipLeveling { get { return Program.IsRussian ? "Автоматическая калибровка стола перед печатью" : "Automatic bed leveling before print"; } }

        // Tooltips & Accessibility hints
        public static string TipMenuLanguage { get { return Program.IsRussian ? "Выбор языка интерфейса (Alt+L)" : "Switch interface language (Alt+L)"; } }
        public static string TipMenuPrinters { get { return Program.IsRussian ? "Управление списком принтеров FlashForge (Alt+П)" : "Manage FlashForge printers (Alt+P)"; } }
        public static string TipMenuSettings { get { return Program.IsRussian ? "Тема оформления, конвертер G-Code и обновления (Alt+Н)" : "Theme, G-Code converter, and updates (Alt+S)"; } }
        public static string TipMenuHelp { get { return Program.IsRussian ? "Справка по настройке и работе программы (Alt+О)" : "Help and printer setup guide (Alt+H)"; } }
        public static string TipStatusDot { get { return Program.IsRussian ? "Индикатор связи: зелёный — подключён, жёлтый — пауза, красный — нет связи" : "Connection indicator: green — online, yellow — paused, red — offline"; } }
        public static string TipPrinterSelect { get { return Program.IsRussian ? "Выбор активного 3D-принтера из сохранённых" : "Select active 3D printer from saved devices"; } }
        public static string TipPrinterIp { get { return Program.IsRussian ? "Локальный IP-адрес выбранного принтера" : "Local IP address of the selected printer"; } }
        public static string TipAddPrinter { get { return Program.IsRussian ? "Открыть окно добавления и настройки принтеров" : "Open printer manager to add a printer"; } }
        public static string TipRefresh { get { return Program.IsRussian ? "Принудительно обновить статус принтера сейчас" : "Force refresh printer status now"; } }
        public static string TipDropZone { get { return Program.IsRussian ? "Перетащите сюда файл .gcode, .3mf или .gx, либо нажмите для выбора" : "Drag and drop a .gcode, .3mf, or .gx file here, or click to browse"; } }
        public static string TipConvertBtn { get { return Program.IsRussian ? "Конвертировать .gcode файл для совместимости с FlashPrint 5" : "Convert .gcode file for FlashPrint 5 compatibility"; } }
        public static string TipPreviewBtn { get { return Program.IsRussian ? "Открыть миниатюру 3D-модели (640x480)" : "Open 3D model thumbnail preview (640x480)"; } }
        public static string TipCameraBtn { get { return Program.IsRussian ? "Открыть живой видеопоток с камеры принтера (640x480)" : "Open live camera stream from the printer (640x480)"; } }
        public static string MsgCameraError { get { return Program.IsRussian ? "Не удалось открыть видеопоток" : "Failed to open camera stream"; } }
        public static string TipPrintBtn { get { return Program.IsRussian ? "Отправить выбранный файл на активный принтер по локальной сети" : "Upload and print the selected file over local LAN"; } }
        public static string MsgNoThumbnail { get { return Program.IsRussian ? "Миниатюра модели недоступна для этого файла." : "Model thumbnail is not available for this file."; } }
        public static string BtnDebugInfo { get { return Program.IsRussian ? "Отладка (Debug)" : "Debug Information"; } }
        public static string TitleDebugWindow { get { return Program.IsRussian ? "Отладочная информация — Flash Decompiler" : "Debug Information — Flash Decompiler"; } }
        public static string BtnCopy { get { return Program.IsRussian ? "Копировать" : "Copy"; } }
        public static string BtnOpenFolder { get { return Program.IsRussian ? "Открыть папку" : "Open Folder"; } }
        public static string MsgDebugCopied { get { return Program.IsRussian ? "Отладочная информация скопирована в буфер обмена." : "Debug information has been copied to the clipboard."; } }
        public static string BtnCopyRawJson { get { return Program.IsRussian ? "Копировать RAW JSON" : "Copy RAW JSON"; } }
        public static string MsgRawJsonCopiedFormat { get { return Program.IsRussian ? "RAW JSON для принтера «{0}» скопирован в буфер обмена." : "RAW JSON for printer \"{0}\" copied to clipboard."; } }
        public static string DbgPrintersSectionTitle { get { return Program.IsRussian ? "Принтеры и последние полученные параметры" : "Printers & Last Received Parameters"; } }
        public static string DbgColParameter { get { return Program.IsRussian ? "Параметр" : "Parameter"; } }
        public static string DbgColValue { get { return Program.IsRussian ? "Значение" : "Value"; } }
        public static string MsgDebugSavedToFolderFormat { get { return Program.IsRussian ? "Отчёт успешно сохранён.\n\nФайл: {0}\nПапка: {1}" : "Debug report saved successfully.\n\nFile: {0}\nFolder: {1}"; } }

        public static string BtnTestingPrinter { get { return Program.IsRussian ? "Проверка..." : "Testing..."; } }
        public static string TitlePrinterTestOk { get { return Program.IsRussian ? "Принтер подключён" : "Printer Connected"; } }
        public static string TitlePrinterTestError { get { return Program.IsRussian ? "Ошибка подключения к принтеру" : "Printer Connection Error"; } }

        public static string FormatPrinterTestSuccess(string detectedName, double? nozzle, double? bed)
        {
            string namePart = string.IsNullOrEmpty(detectedName) ? "FlashForge" : detectedName;
            string tempsPart = (nozzle.HasValue && bed.HasValue)
                ? string.Format("{0:0}° / {1:0}°", nozzle.Value, bed.Value)
                : "—";
            if (Program.IsRussian)
            {
                return string.Format(
                    "Настройки сохранены. Связь с принтером «{0}» успешно установлена, данные получены (сопло/стол: {1}).",
                    namePart, tempsPart);
            }
            return string.Format(
                "Settings saved. Connected to printer \"{0}\" successfully, telemetry received (nozzle/bed: {1}).",
                namePart, tempsPart);
        }

        public static string FormatPrinterAuthError(int errorCode, string rawMsg)
        {
            string detail = string.IsNullOrEmpty(rawMsg) ? "—" : rawMsg;
            if (Program.IsRussian)
            {
                return string.Format(
                    "Принтер отклонил запрос (код ошибки: {0}).\nОтвет принтера: {1}\n\nНаиболее вероятная причина — неверный Check Code (проверочный код) или Serial Number (SN). Проверьте эти значения на экране принтера в меню «Настройки -> Сеть» и сохраните снова.",
                    errorCode, detail);
            }
            return string.Format(
                "The printer rejected the request (error code: {0}).\nPrinter response: {1}\n\nMost likely cause: incorrect Check Code or Serial Number (SN). Please verify these values on the printer touchscreen under Settings -> Network and save again.",
                errorCode, detail);
        }

        public static string FormatPrinterHttpError(int httpCode)
        {
            if (Program.IsRussian)
            {
                return string.Format(
                    "Принтер ответил с ошибкой HTTP {0}.\n\nПроверьте, включён ли режим локальной сети (LAN Only) на принтере, а также корректность Serial Number и Check Code.",
                    httpCode);
            }
            return string.Format(
                "The printer returned HTTP error {0}.\n\nPlease check that LAN Only mode is enabled on the printer and verify your Serial Number and Check Code.",
                httpCode);
        }

        public static string FormatPrinterParseError(int httpCode, string err)
        {
            if (Program.IsRussian)
            {
                return string.Format(
                    "Получен некорректный ответ от принтера (HTTP {0}): {1}",
                    httpCode, err);
            }
            return string.Format(
                "Received an invalid response from the printer (HTTP {0}): {1}",
                httpCode, err);
        }

        public static string FormatPrinterOfflineError(string ip)
        {
            if (Program.IsRussian)
            {
                return string.Format(
                    "Настройки сохранены, но принтер по адресу {0} сейчас не отвечает.\n\nУбедитесь, что принтер включён, подключён к той же локальной сети Wi-Fi/Ethernet, а IP-адрес указан верно.",
                    ip);
            }
            return string.Format(
                "Settings saved, but the printer at {0} did not respond.\n\nMake sure the printer is powered on, connected to the same local Wi-Fi/Ethernet network, and the IP address is correct.",
                ip);
        }
        public static string TipPrintNow { get { return Program.IsRussian ? "Автоматически запустить печать сразу после загрузки файла" : "Start printing automatically right after upload"; } }
        public static string TipUploadProgress { get { return Program.IsRussian ? "Индикатор прогресса отправки файла на принтер" : "File upload progress bar"; } }
        public static string TipCardStatus { get { return Program.IsRussian ? "Текущий статус принтера, имя файла, прогресс и вес модели" : "Current printer status, file name, progress, and model weight"; } }
        public static string TipCardRemaining { get { return Program.IsRussian ? "Оставшееся время печати и расчётное время завершения" : "Remaining print time and estimated completion time"; } }
        public static string TipCardLayer { get { return Program.IsRussian ? "Текущий/общий слой и прошедшее время печати" : "Current/total layer and elapsed print time"; } }
        public static string TipCardNozzle { get { return Program.IsRussian ? "Текущая и целевая температура сопла" : "Current and target nozzle temperature"; } }
        public static string TipCardBed { get { return Program.IsRussian ? "Текущая и целевая температура стола" : "Current and target bed temperature"; } }
        public static string TipPauseBtn { get { return Program.IsRussian ? "Приостановить или продолжить текущую печать" : "Pause or resume the active print job"; } }
        public static string TipStopBtn { get { return Program.IsRussian ? "Остановить текущую печать (с запросом подтверждения)" : "Stop the active print job (asks for confirmation)"; } }
        public static string TipPrintersList { get { return Program.IsRussian ? "Список сохранённых принтеров (до 8 устройств)" : "List of saved printers (up to 8 devices)"; } }
        public static string TipPrinterNameField { get { return Program.IsRussian ? "Произвольное имя принтера (если пусто — подтянется автоматически)" : "Custom printer name (auto-filled if left blank)"; } }
        public static string TipPrinterIpField { get { return Program.IsRussian ? "IPv4-адрес принтера в локальной сети, например 192.168.1.100" : "Printer local IPv4 address, e.g. 192.168.1.100"; } }
        public static string TipPrinterSerialField { get { return Program.IsRussian ? "Серийный номер (SN) из меню настроек сети принтера" : "Serial Number (SN) from printer network settings"; } }
        public static string TipPrinterCheckCodeField { get { return Program.IsRussian ? "Код доступа (Check Code) из меню настроек сети принтера" : "Access Check Code from printer network settings"; } }
        public static string TipPollInterval { get { return Program.IsRussian ? "Как часто программа запрашивает статус у этого принтера" : "How often the app polls this printer for status"; } }
        public static string TipDeletePrinter { get { return Program.IsRussian ? "Удалить выбранный принтер из списка" : "Remove selected printer from the list"; } }
        public static string TipSavePrinter { get { return Program.IsRussian ? "Сохранить параметры выбранного принтера" : "Save changes for the selected printer"; } }
        public static string TipThemeSelect { get { return Program.IsRussian ? "Выберите системную, тёмную или светлую тему оформления" : "Choose System, Dark, or Light appearance theme"; } }
        public static string TipShiftInput { get { return Program.IsRussian ? "Величина сдвига стартовой линии к центру стола в миллиметрах (по умолчанию 5 мм)" : "Inward shift distance for the startup purge line in mm (default 5 mm)"; } }
        public static string TipAutoUpdates { get { return Program.IsRussian ? "Автоматически проверять наличие новых релизов на GitHub при запуске" : "Automatically check GitHub for new releases on startup"; } }
        public static string TipCheckUpdateBtn { get { return Program.IsRussian ? "Проверить наличие новой версии на GitHub прямо сейчас" : "Check GitHub for a newer version right now"; } }

        public static string CardStatusTitle { get { return Program.IsRussian ? "СТАТУС ПЕЧАТИ" : "PRINT STATUS"; } }
        public static string CardModelWeightPrefix { get { return Program.IsRussian ? "Модель" : "Model"; } }
        public static string CardRemainingTitle { get { return Program.IsRussian ? "ОСТАЛОСЬ" : "REMAINING"; } }
        public static string CardLayerTitle { get { return Program.IsRussian ? "СЛОЙ" : "LAYER"; } }
        public static string CardElapsedPrefix { get { return Program.IsRussian ? "печать идёт" : "elapsed"; } }
        public static string CardNozzleTitle { get { return Program.IsRussian ? "СОПЛО" : "NOZZLE"; } }
        public static string CardBedTitle { get { return Program.IsRussian ? "СТОЛ" : "BED"; } }
        public static string TelEtaPrefix { get { return Program.IsRussian ? "до" : "ETA"; } }
        public static string UnitGrams { get { return Program.IsRussian ? "г" : "g"; } }
        public static string UnitHour { get { return Program.IsRussian ? "ч" : "h"; } }
        public static string UnitMin { get { return Program.IsRussian ? "м" : "m"; } }

        public static string TitleConfirmStop { get { return Program.IsRussian ? "Остановка печати" : "Stop Print"; } }
        public static string MsgConfirmStopPrint { get { return Program.IsRussian ? "Вы уверены, что хотите прекратить печать?" : "Are you sure you want to stop printing?"; } }
        public static string MsgCommandSent { get { return Program.IsRussian ? "Команда отправлена на принтер" : "Command sent to printer"; } }
        public static string MsgCommandFailed { get { return Program.IsRussian ? "Не удалось выполнить команду" : "Command failed"; } }

        public static string UploadStarting { get { return Program.IsRussian ? "Подключение к принтеру..." : "Connecting to printer..."; } }
        public static string UploadInProgress { get { return Program.IsRussian ? "Отправка файла" : "Uploading file"; } }
        public static string UploadSuccess { get { return Program.IsRussian ? "Файл успешно получен принтером" : "File received by printer"; } }
        public static string UploadFailed { get { return Program.IsRussian ? "Ошибка отправки" : "Upload failed"; } }

        public static string PrintersWindowTitle { get { return Program.IsRussian ? "Принтеры FlashForge (до 8)" : "FlashForge Printers (up to 8)"; } }
        public static string LblPrinterName { get { return Program.IsRussian ? "Название (опционально):" : "Name (optional):"; } }
        public static string LblPrinterIp { get { return Program.IsRussian ? "IP-адрес (IPv4):" : "IP Address (IPv4):"; } }
        public static string LblPrinterSerial { get { return Program.IsRussian ? "Serial Number (SN):" : "Serial Number (SN):"; } }
        public static string LblPrinterCheckCode { get { return Program.IsRussian ? "Check Code:" : "Check Code:"; } }
        public static string LblPollInterval { get { return Program.IsRussian ? "Частота обновления статуса:" : "Status refresh interval:"; } }
        public static string PollOption15s { get { return Program.IsRussian ? "Раз в 15 секунд" : "Every 15 seconds"; } }
        public static string PollOption1m { get { return Program.IsRussian ? "Раз в 1 минуту" : "Every 1 minute"; } }
        public static string PollOption5m { get { return Program.IsRussian ? "Раз в 5 минут" : "Every 5 minutes"; } }

        public static string BtnAdd { get { return Program.IsRussian ? "Добавить" : "Add"; } }
        public static string BtnDelete { get { return Program.IsRussian ? "Удалить" : "Delete"; } }
        public static string BtnSavePrinter { get { return Program.IsRussian ? "Сохранить принтер" : "Save Printer"; } }
        public static string BtnClose { get { return Program.IsRussian ? "Закрыть" : "Close"; } }
        public static string MsgInvalidIp { get { return Program.IsRussian ? "Введите корректный IPv4-адрес (например, 192.168.1.100)." : "Please enter a valid IPv4 address (e.g., 192.168.1.100)."; } }
        public static string MsgConfirmDeletePrinter { get { return Program.IsRussian ? "Удалить принтер {0}?" : "Delete printer {0}?"; } }
        public static string MsgNoPrinterSelected { get { return Program.IsRussian ? "Сначала добавьте и выберите принтер в меню «Принтеры»." : "Please add and select a printer in the Printers menu first."; } }
        public static string MsgEmptyFile { get { return Program.IsRussian ? "Файл пуст." : "The file is empty."; } }
        public static string Msg3mfNotSliced { get { return Program.IsRussian ? "Выбранный 3MF-файл не содержит нарезанный G-код для печати.\n\nПодготовьте 3MF-файл к печати в программе-слайсере (нарежьте модель и экспортируйте файл для печати)." : "The selected 3MF file does not contain sliced G-code for printing.\n\nPlease prepare (slice) the 3MF file for printing in your slicer software first."; } }

        public static string SettingsWindowTitle { get { return Program.IsRussian ? "Настройки — Flash Decompiler" : "Settings — Flash Decompiler"; } }
        public static string SettingsConverterCardTitle { get { return Program.IsRussian ? "Конвертер G-Code" : "G-Code Converter"; } }
        public static string SettingsThemeLabel { get { return Program.IsRussian ? "Тема оформления:" : "Appearance theme:"; } }
        public static string ThemeSystem { get { return Program.IsRussian ? "Системная (по умолчанию)" : "System (Default)"; } }
        public static string ThemeDark { get { return Program.IsRussian ? "Тёмная" : "Dark"; } }
        public static string ThemeLight { get { return Program.IsRussian ? "Светлая" : "Light"; } }
        public static string SettingsAutoUpdates { get { return Program.IsRussian ? "Проверять обновления (GitHub)" : "Check for updates (GitHub)"; } }
        public static string LblCurrentVersionPrefix { get { return Program.IsRussian ? "Текущая версия" : "Current version"; } }
        public static string BtnCheckUpdate { get { return Program.IsRussian ? "Обновить" : "Check for Updates"; } }
        public static string BtnOpenProjectPage { get { return Program.IsRussian ? "Открыть страницу проекта" : "Open Project Page"; } }
        public static string BtnContactAuthor { get { return Program.IsRussian ? "Связаться с автором" : "Contact Author"; } }
        public static string TitleUpdateCheck { get { return Program.IsRussian ? "Обновление Flash Decompiler" : "Flash Decompiler Update"; } }
        public static string MsgCheckingUpdates { get { return Program.IsRussian ? "Проверка..." : "Checking..."; } }
        public static string MsgUpdateAvailableFormat { get { return Program.IsRussian ? "Доступна новая версия v{0} (текущая: v{1}).\n\nОткрыть страницу GitHub для скачивания?" : "A new version v{0} is available (current: v{1}).\n\nOpen GitHub release page to download?"; } }
        public static string MsgUpToDateFormat { get { return Program.IsRussian ? "У вас установлена актуальная версия (v{0})." : "You are running the latest version (v{0})."; } }
        public static string MsgUpdateCheckFailed { get { return Program.IsRussian ? "Не удалось проверить обновления: {0}" : "Failed to check for updates: {0}"; } }

        public static string SettingsEnablePurgeFix { get { return Program.IsRussian ? "Сдвигать координаты за пределами стола" : "Shift out-of-bounds coordinates inward"; } }
        public static string SettingsPurgeTooltip
        {
            get
            {
                return Program.IsRussian
                    ? "Сдвигает стартовую линию прочистки сопла (-110..+110 мм) к центру стола.\n\nГеометрия самой 3D-модели при этом не изменяется."
                    : "Shifts the startup nozzle purge line (-110..+110 mm) inward into the safe bed zone.\n\nYour 3D model geometry remains untouched.";
            }
        }
        public static string SettingsEnableArcFix { get { return Program.IsRussian ? "Конвертировать дуги G2/G3 в линии G1" : "Convert G2/G3 arcs to G1 segments"; } }
        public static string SettingsArcTooltip
        {
            get
            {
                return Program.IsRussian
                    ? "Разбивает круговые дуги G2/G3 на плавные отрезки G1 (~0.35 мм) и упрощает спиральный Z-hop.\n\nНеобходимо для корректного отображения и печати в FlashPrint 5."
                    : "Subdivides circular G2/G3 arcs into smooth ~0.35 mm G1 segments and simplifies spiral Z-hops.\n\nRequired for accurate preview and printing in FlashPrint 5.";
            }
        }
        public static string SettingsShiftLabel { get { return Program.IsRussian ? "Сдвиг стартовой линии к центру (мм):" : "Startup line inward shift (mm):"; } }
        public static string SettingsShiftHintFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Крайние координаты -110 / +110 мм будут сдвинуты до -{0} / +{0} мм.\nЗначение сохраняется в реестре Windows после нажатия «Сохранить»."
                    : "Edge coordinates -110 / +110 mm will be shifted to -{0} / +{0} mm.\nThe value is saved in the Windows Registry when you click Save.";
            }
        }
        public static string BtnSave { get { return Program.IsRussian ? "Сохранить" : "Save"; } }
        public static string BtnCancel { get { return Program.IsRussian ? "Отмена" : "Cancel"; } }

        public static string DropZonePrompt { get { return Program.IsRussian ? "Перетащите файл .gcode, .3mf или .gx сюда\n(или нажмите, чтобы выбрать)" : "Drag & drop .gcode, .3mf, or .gx file here\n(or click to browse)"; } }
        public static string DropZoneSelectedPrefix { get { return Program.IsRussian ? "Выбран файл:" : "Selected file:"; } }
        public static string OpenDialogTitle { get { return Program.IsRussian ? "Выберите файл для печати или конвертации" : "Select a file to print or convert"; } }
        public static string OpenDialogFilter { get { return Program.IsRussian ? "Файлы 3D-печати (*.gcode;*.3mf;*.gx)|*.gcode;*.3mf;*.gx|Все файлы (*.*)|*.*" : "3D Print files (*.gcode;*.3mf;*.gx)|*.gcode;*.3mf;*.gx|All files (*.*)|*.*"; } }
        public static string TitleDone { get { return Program.IsRussian ? "Flash Decompiler — Готово" : "Flash Decompiler — Done"; } }
        public static string TitleNoChanges { get { return Program.IsRussian ? "Flash Decompiler — Без изменений" : "Flash Decompiler — No Changes"; } }
        public static string TitleError { get { return Program.IsRussian ? "Flash Decompiler — Ошибка" : "Flash Decompiler — Error"; } }
        public static string MsgSuccessFormat { get { return Program.IsRussian ? "Конвертация успешно завершена.\n\nИсправлено строк стартовой линии: {0}\nСконвертировано строк экструзии (M83 -> M82): {1}\nЛинеаризовано дуг (G2/G3 -> G1): {2}\nВсего изменено строк: {3}" : "Conversion completed successfully.\n\nStartup purge lines fixed: {0}\nExtrusion lines converted (M83 -> M82): {1}\nArcs linearized (G2/G3 -> G1): {2}\nTotal modified lines: {3}"; } }
        public static string MsgNoChanges { get { return Program.IsRussian ? "Файл уже совместим с FlashPrint 5. Файл не изменялся." : "The file is already compatible with FlashPrint 5. No changes made."; } }
        public static string MsgInvalidFile { get { return Program.IsRussian ? "Поддерживаются только файлы .gcode, .3mf и .gx." : "Only .gcode, .3mf, and .gx files are supported."; } }
        public static string MsgInvalidGcodeOnly { get { return Program.IsRussian ? "Конвертация поддерживается только для файлов .gcode." : "Conversion is only supported for .gcode files."; } }
        public static string MsgAccessErrorFormat { get { return Program.IsRussian ? "Не удалось обработать файл {0}. Проверьте, не открыт ли он в другой программе." : "Failed to process file {0}. Check if it is open in another program."; } }

        public static string FormatStatusBadge(string status)
        {
            if (Program.IsRussian)
            {
                if (status == "ready") return "ГОТОВ";
                if (status == "printing") return "ПЕЧАТЬ";
                if (status == "paused") return "ПАУЗА";
                if (status == "completed") return "ЗАВЕРШЕНО";
                if (status == "error") return "ОШИБКА";
                return "НЕТ СВЯЗИ";
            }
            else
            {
                if (status == "ready") return "READY";
                if (status == "printing") return "PRINTING";
                if (status == "paused") return "PAUSED";
                if (status == "completed") return "COMPLETED";
                if (status == "error") return "ERROR";
                return "OFFLINE";
            }
        }

        public static string BuildHelpHtml(bool russian, bool dark)
        {
            string bg = dark ? "#202020" : "#ffffff";
            string fg = dark ? "#f3f3f3" : "#222222";
            string h1c = dark ? "#60a5fa" : "#0078d4";
            string h2c = dark ? "#ffffff" : "#111111";
            string border = dark ? "#404040" : "#dddddd";
            string codeBg = dark ? "#333333" : "#f3f4f6";
            string boxBg = dark ? "#2b2b2b" : "#f0f7ff";

            string css = string.Format(
                "body{{font-family:'Segoe UI',sans-serif;font-size:13px;background:{0};color:{1};line-height:1.6;margin:18px;}}" +
                "h1{{font-size:17px;color:{2};border-bottom:1px solid {4};padding-bottom:8px;margin-top:0;margin-bottom:14px;}}" +
                "h2{{font-size:14px;color:{3};margin-top:18px;margin-bottom:8px;}}" +
                "p{{margin-top:0;margin-bottom:12px;}}" +
                "ul,ol{{margin-top:4px;margin-bottom:12px;padding-left:20px;}}" +
                "li{{margin-bottom:8px;}}" +
                "a{{color:{2};text-decoration:underline;}}" +
                "code{{background:{5};padding:2px 5px;font-family:Consolas,monospace;font-size:12px;}}" +
                ".box{{background:{6};border-left:3px solid {2};padding:10px 14px;margin:14px 0;}}",
                bg, fg, h1c, h2c, border, codeBg, boxBg);

            if (russian)
            {
                return "<!DOCTYPE html><html><head><meta charset='utf-8'><style>" + css + "</style></head><body>" +
                    "<h1>Flash Decompiler v3.0 — Справка</h1>" +
                    "<p>Утилита объединяет две задачи для владельцев 3D-принтеров <b>FlashForge</b> (Adventurer 5M, 5M Pro, AD5X, Guider 3 и др.): конвертацию файлов <code>.gcode</code> под <b>FlashPrint 5</b> и прямое управление принтером по локальной сети без облачных сервисов.</p>" +
                    "<p>Тему оформления (Системная, Тёмная или Светлая) и проверку обновлений через GitHub можно настроить в меню <b>Настройки</b>. Доступны горячие клавиши меню: <code>Alt+L</code> (Language), <code>Alt+П</code> (Принтеры), <code>Alt+Н</code> (Настройки), <code>Alt+О</code> (Помощь).</p>" +

                    "<h2>1. Подключение и настройка принтера</h2>" +
                    "<p>Перед добавлением принтера убедитесь, что компьютер и 3D-принтер находятся в одной локальной сети (Wi-Fi или Ethernet).</p>" +
                    "<ol>" +
                    "<li>На экране принтера откройте <b>Настройки &rarr; Сеть</b> и включите режим локальной сети (<b>LAN Only</b>), если он предусмотрен вашей прошивкой.</li>" +
                    "<li>Выпишите три параметра с экрана принтера: <b>IP-адрес</b> (например, <code>192.168.1.100</code>), <b>Serial Number (SN)</b> и <b>Check Code</b>.</li>" +
                    "<li>В программе нажмите <b>Добавить</b> в верхней панели (или откройте меню <b>Принтеры</b>), введите данные, выберите индивидуальную <b>частоту обновления статуса</b> (15 сек / 1 мин / 5 мин) и нажмите <b>Сохранить принтер</b>. Можно сохранить до 8 устройств.</li>" +
                    "</ol>" +
                    "<div class='box'><b>Бережная работа с сетью:</b> программа отправляет строго по одному HTTP-запросу раз в выбранный интервал, немедленно закрывает соединение после ответа (<code>KeepAlive = false</code>) и ставит опрос на паузу во время загрузки файла.</div>" +

                    "<h2>2. Мониторинг и статусы принтера</h2>" +
                    "<p>Нижние карточки автоматически обновляются с выбранной для принтера периодичностью:</p>" +
                    "<ul>" +
                    "<li><b>Статус печати:</b> <code>ГОТОВ</code>, <code>ПЕЧАТЬ</code>, <code>ПАУЗА</code>, <code>ЗАВЕРШЕНО</code>, <code>ОШИБКА</code> или <code>НЕТ СВЯЗИ</code>.</li>" +
                    "<li><b>Прогресс и вес:</b> имя печатаемого файла, полоса выполнения в процентах и расчётный вес модели в граммах.</li>" +
                    "<li><b>Осталось и Слой:</b> оставшееся время, расчётное время окончания (<code>до ЧЧ:ММ</code>), текущий/общий слой и прошедшее время печати.</li>" +
                    "<li><b>Сопло и Стол:</b> текущая и целевая температура с цветными шкалами нагрева. Если данных нет или печать не идёт, выводится прочерк (<code>—</code>).</li>" +
                    "</ul>" +

                    "<h2>3. Управление печатью</h2>" +
                    "<p>Перетащите файл <code>.gcode</code>, <code>.3mf</code> или <code>.gx</code> в верхнее окно и нажмите <b>Печать</b>. Перед отправкой <code>.3mf</code> программа проверяет наличие нарезанного G-кода внутри архива и предупреждает, если файл не подготовлен в слайсере. Галочка <b>Сразу начать печать</b> запускает задание автоматически; <b>Калибровка стола</b> включает автоуровень перед печатью.</p>" +
                    "<p>Кнопка <b>Пауза / Продолжить</b> отправляет команду сразу по нажатию. Кнопка <b>Стоп</b> предварительно запрашивает подтверждение и полностью отменяет текущую печать.</p>" +

                    "<h2>4. Конвертация G-кода (для FlashPrint 5)</h2>" +
                    "<p>Кнопка <b>Конвертировать (.gcode)</b> активна только для файлов <code>.gcode</code> (для <code>.3mf</code> и <code>.gx</code> она автоматически отключается).</p>" +
                    "<ul>" +
                    "<li>Сдвиг стартовой линии прочистки сопла (Purge Line) в безопасную зону стола (по умолчанию 5 мм &rarr; <code>&plusmn;105 мм</code>, настраивается в меню <b>Настройки</b>).</li>" +
                    "<li>Перевод относительной экструзии <code>M83</code> в абсолютную <code>M82</code> с точным пересчётом <code>E</code>.</li>" +
                    "<li>Линеаризация круговых дуг <code>G2/G3</code> в отрезки <code>G1</code> (~0.35 мм) и упрощение спирального Z-hop.</li>" +
                    "</ul>" +

                    "<h2>5. Ссылки и обратная связь</h2>" +
                    "<p><a href='" + GitHubUpdater.ProjectUrl + "'>Страница проекта на GitHub</a></p>" +
                    "<p>Связаться с автором: <a href='" + GitHubUpdater.AuthorEmailUrl + "'>" + GitHubUpdater.AuthorEmail + "</a></p>" +
                    "</body></html>";
            }
            else
            {
                return "<!DOCTYPE html><html><head><meta charset='utf-8'><style>" + css + "</style></head><body>" +
                    "<h1>Flash Decompiler v3.0 — Help</h1>" +
                    "<p>This standalone utility combines two tools for <b>FlashForge</b> 3D printers (Adventurer 5M, 5M Pro, AD5X, Guider 3, etc.): converting <code>.gcode</code> files for <b>FlashPrint 5</b> and local LAN monitoring/printing without cloud services.</p>" +
                    "<p>You can choose the appearance theme (System, Dark, or Light) and configure GitHub update checks in <b>Settings</b>. Keyboard menu shortcuts: <code>Alt+L</code> (Language), <code>Alt+P</code> (Printers), <code>Alt+S</code> (Settings), <code>Alt+H</code> (Help).</p>" +

                    "<h2>1. Printer Setup</h2>" +
                    "<p>Make sure your PC and 3D printer are connected to the same local network (Wi-Fi or Ethernet).</p>" +
                    "<ol>" +
                    "<li>On the printer touchscreen, open <b>Settings &rarr; Network</b> and enable <b>LAN Only</b> mode if available on your firmware.</li>" +
                    "<li>Note three values from the screen: <b>IP Address</b> (e.g., <code>192.168.1.100</code>), <b>Serial Number (SN)</b>, and <b>Check Code</b>.</li>" +
                    "<li>Click <b>Add</b> in the top bar (or open the <b>Printers</b> menu), enter these details, choose the per-printer <b>status refresh interval</b> (15s / 1m / 5m), and click <b>Save Printer</b>. Up to 8 printers are supported.</li>" +
                    "</ol>" +
                    "<div class='box'><b>Network-friendly polling:</b> sends strictly one HTTP request per configured interval, closes every connection immediately after reading (<code>KeepAlive = false</code>), and pauses polling during file upload.</div>" +

                    "<h2>2. Monitoring &amp; Printer Statuses</h2>" +
                    "<p>The telemetry cards refresh automatically at the printer's configured interval:</p>" +
                    "<ul>" +
                    "<li><b>Print Status:</b> <code>READY</code>, <code>PRINTING</code>, <code>PAUSED</code>, <code>COMPLETED</code>, <code>ERROR</code>, or <code>OFFLINE</code>.</li>" +
                    "<li><b>Progress &amp; Weight:</b> active file name, progress bar with percentage, and estimated filament weight in grams.</li>" +
                    "<li><b>Remaining &amp; Layer:</b> remaining time, estimated completion time (<code>ETA HH:MM</code>), current/total layer, and elapsed print time.</li>" +
                    "<li><b>Nozzle &amp; Bed:</b> current/target temperatures with visual heating bars. Unavailable or idle values display a dash (<code>—</code>).</li>" +
                    "</ul>" +

                    "<h2>3. Print Controls</h2>" +
                    "<p>Drag &amp; drop a <code>.gcode</code>, <code>.3mf</code>, or <code>.gx</code> file and click <b>Print</b>. Before uploading a <code>.3mf</code> file, the app verifies that it contains sliced G-code and warns you if it has not been sliced yet. Check <b>Start print immediately</b> to auto-start, and <b>Bed leveling</b> to run auto-leveling before printing.</p>" +
                    "<p><b>Pause / Resume</b> sends the command immediately on click. <b>Stop</b> asks for confirmation before cancelling the active print job.</p>" +

                    "<h2>4. G-Code Conversion (for FlashPrint 5)</h2>" +
                    "<p>The <b>Convert (.gcode)</b> button is enabled only for <code>.gcode</code> files (disabled for <code>.3mf</code> and <code>.gx</code>).</p>" +
                    "<ul>" +
                    "<li>Startup purge line shift into the safe build plate zone (default 5 mm &rarr; <code>&plusmn;105 mm</code>, configurable in <b>Settings</b>).</li>" +
                    "<li>Relative extrusion <code>M83</code> to absolute <code>M82</code> conversion with exact <code>E</code> recalculation.</li>" +
                    "<li>Arc linearization (<code>G2/G3</code> &rarr; <code>G1</code> ~0.35 mm segments) and spiral Z-hop simplification.</li>" +
                    "</ul>" +

                    "<h2>5. Links &amp; Contact</h2>" +
                    "<p><a href='" + GitHubUpdater.ProjectUrl + "'>GitHub Project Page</a></p>" +
                    "<p>Contact author: <a href='" + GitHubUpdater.AuthorEmailUrl + "'>" + GitHubUpdater.AuthorEmail + "</a></p>" +
                    "</body></html>";
            }
        }
    }
}
