/*
 * ============================================================================
 * Flash Decompiler — G-Code Converter (Flash Studio Desktop -> FlashPrint 5) v1.8
 * ============================================================================
 *
 * PURPOSE:
 *   This lightweight standalone Windows utility converts .gcode files exported
 *   from Flash Studio Desktop (Orca-FlashForge) into a format fully compatible
 *   with FlashPrint 5, fixing build-plate boundary errors, missing preview
 *   lines (M83 -> M82), and broken circular arcs (G2/G3 -> G1).
 *
 * TARGET HARDWARE:
 *   - Manufacturer: FlashForge
 *   - Primary Model: Adventurer 5M (220 x 220 mm build plate, X/Y range: -110 to +110 mm)
 *   - Compatibility: Also compatible with other FlashForge printers sharing
 *     the same 220 x 220 mm centered coordinate system (e.g., Adventurer 5M Pro).
 *
 * WHAT IT DOES:
 *   1. Startup Purge Line Boundary Fix (Configurable in Settings):
 *      Isolates ONLY the startup G-code block (skipping CONFIG_BLOCK and
 *      THUMBNAIL_BLOCK, stopping at ;LAYER_CHANGE or ; filament start gcode).
 *      Shifts G0/G1 X/Y coordinates exceeding the configured safe boundary
 *      inward by a user-defined offset (default 10.0 mm -> +/-100.0 mm).
 *   2. Relative to Absolute Extrusion Conversion (M83 -> M82):
 *      Replaces M83 with M82 and recalculates all E values across the executable
 *      G-code using high-precision decimal arithmetic, handling G92 E resets.
 *   3. Hardened Arc Linearization (G2/G3/G02/G03 -> G1, Configurable in Settings):
 *      Converts I/J and R-format arcs into smooth ~0.35 mm G1 segments using
 *      start-to-end radius interpolation (Klipper/Marlin method) and epsilon
 *      guards against 360-degree flips on large-radius arcs. Simplifies spiral
 *      Z-hops to vertical G1 Z moves and comments out G17 plane commands.
 *   4. Number Normalization:
 *      Adds leading zeros to shorthand decimals (e.g., .8 -> 0.8, -.8 -> -0.8).
 *   5. Settings & Language Persistence:
 *      Saves user preferences in HKEY_CURRENT_USER\Software\FlashDecompiler.
 *
 * COMPATIBILITY:
 *   Built for Windows 10 / 11 using standard .NET Framework 4.x (C# 5 / csc.exe).
 *   Zero external dependencies. Supports automatic OS language detection and
 *   manual switching between English and Russian.
 * ============================================================================
 */

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace FlashDecompiler
{
    // Holds per-file conversion metrics displayed in the diagnostic summary dialog
    internal struct ConversionStats
    {
        public int PurgeLinesFixed;
        public int ExtrusionLinesConverted;
        public int ArcsLinearized;
        public int M83ReplacedCount;
        public int TotalModifiedLines;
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

        public bool EnablePurgeFix;
        public decimal PurgeShiftMm;
        public bool EnableArcFix;
        public string Language; // "ru", "en", or empty (auto-detect OS locale)

        // Initializes settings with default values (C# 5 compatible)
        public AppSettings()
        {
            EnablePurgeFix = true;
            PurgeShiftMm = 10.0m; // Default 10 mm inward shift (-110 -> -100 mm)
            EnableArcFix = true;  // Default enabled: convert G2/G3 arcs to G1 segments
            Language = string.Empty;
        }

        // Resolves whether Russian UI should be active based on saved preference or OS UI culture
        public bool ResolveIsRussian()
        {
            if (string.Equals(Language, "ru", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(Language, "en", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);
        }

        // Loads user settings from the current user's Windows Registry key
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
                            int enableInt;
                            if (int.TryParse(enableObj.ToString(), out enableInt))
                            {
                                settings.EnablePurgeFix = (enableInt != 0);
                            }
                        }

                        object arcObj = key.GetValue(KeyEnableArcFix);
                        if (arcObj != null)
                        {
                            int arcInt;
                            if (int.TryParse(arcObj.ToString(), out arcInt))
                            {
                                settings.EnableArcFix = (arcInt != 0);
                            }
                        }

                        object shiftObj = key.GetValue(KeyPurgeShiftMm);
                        if (shiftObj != null)
                        {
                            decimal parsedShift;
                            if (decimal.TryParse(shiftObj.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsedShift))
                            {
                                if (parsedShift >= 0.0m && parsedShift <= 30.0m)
                                {
                                    settings.PurgeShiftMm = parsedShift;
                                }
                            }
                        }

                        object langObj = key.GetValue(KeyLanguage);
                        if (langObj != null)
                        {
                            string langStr = langObj.ToString().Trim().ToLowerInvariant();
                            if (langStr == "ru" || langStr == "en")
                            {
                                settings.Language = langStr;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Fall back to defaults if registry access fails
            }
            return settings;
        }

        // Persists current user settings to the Windows Registry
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
                        key.SetValue(KeyPurgeShiftMm, PurgeShiftMm.ToString("0.##", CultureInfo.InvariantCulture), RegistryValueKind.String);
                        if (!string.IsNullOrEmpty(Language))
                        {
                            key.SetValue(KeyLanguage, Language, RegistryValueKind.String);
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry write errors gracefully
            }
        }
    }

    static class Program
    {
        // Bed geometry and arc approximation constants
        private const decimal BedHalfSize = 110.0m;
        private const double ArcSegmentLengthMm = 0.35;
        private static readonly bool OverwriteOriginal = true; // true = atomic overwrite, false = save as _fixed

        // Active UI language flag (loaded from Registry or auto-detected from OS locale)
        public static bool IsRussian =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

        // Compiled regular expressions for G-code parsing (supports G0/G00, G1/G01, G2/G02, G3/G03)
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

        // Application entry point: loads saved language and runs headless conversion or opens the GUI
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            AppSettings initialSettings = AppSettings.Load();
            IsRussian = initialSettings.ResolveIsRussian();

            // Headless / Shortcut Drag-and-Drop Mode
            if (args != null && args.Length > 0)
            {
                RunSingleFileWithMessageBox(args[0], true);
                return;
            }

            // GUI Mode
            Application.Run(new MainForm());
        }

        // Validates the input file path, runs G-code conversion, plays a notification sound, and shows a result dialog
        public static void RunSingleFileWithMessageBox(string filePath, bool playSound)
        {
            if (string.IsNullOrEmpty(filePath) ||
                !File.Exists(filePath) ||
                !string.Equals(Path.GetExtension(filePath), ".gcode", StringComparison.OrdinalIgnoreCase))
            {
                if (playSound) SystemSounds.Hand.Play();
                MessageBox.Show(
                    Strings.MsgInvalidFile,
                    Strings.TitleError,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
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
                        string.Format(
                            Strings.MsgSuccessFormat,
                            stats.PurgeLinesFixed,
                            stats.ExtrusionLinesConverted,
                            stats.ArcsLinearized,
                            stats.TotalModifiedLines),
                        Strings.TitleDone,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                else
                {
                    if (playSound) SystemSounds.Asterisk.Play();
                    MessageBox.Show(
                        Strings.MsgNoChanges,
                        Strings.TitleNoChanges,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
            }
            catch (Exception)
            {
                if (playSound) SystemSounds.Hand.Play();
                MessageBox.Show(
                    string.Format(Strings.MsgAccessErrorFormat, Path.GetFileName(filePath)),
                    Strings.TitleError,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        // Streams a .gcode file line by line, applies startup/extrusion/arc conversions, and atomically writes the result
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

                    double curX = 0.0;
                    double curY = 0.0;
                    double curZ = 0.0;
                    decimal curE = 0m;

                    Encoding utf8NoBom = new UTF8Encoding(false);

                    byte[] lineBytes;
                    byte[] eolBytes;

                    while (ReadRawLine(input, out lineBytes, out eolBytes))
                    {
                        string lineText = utf8NoBom.GetString(lineBytes);
                        string cleanLine = lineText.TrimStart('\uFEFF');
                        string trimmed = cleanLine.TrimStart();

                        if (trimmed.StartsWith("; CONFIG_BLOCK_START", StringComparison.OrdinalIgnoreCase))
                        {
                            inConfigBlock = true;
                        }
                        else if (trimmed.StartsWith("; CONFIG_BLOCK_END", StringComparison.OrdinalIgnoreCase))
                        {
                            inConfigBlock = false;
                        }

                        if (trimmed.StartsWith("; THUMBNAIL_BLOCK_START", StringComparison.OrdinalIgnoreCase))
                        {
                            inThumbnailBlock = true;
                        }
                        else if (trimmed.StartsWith("; THUMBNAIL_BLOCK_END", StringComparison.OrdinalIgnoreCase))
                        {
                            inThumbnailBlock = false;
                        }

                        if (inStartupBlock && !inConfigBlock && !inThumbnailBlock &&
                            (trimmed.StartsWith(";LAYER_CHANGE", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("; filament start gcode", StringComparison.OrdinalIgnoreCase)))
                        {
                            inStartupBlock = false;
                        }

                        if (!inConfigBlock && !inThumbnailBlock && trimmed.Length > 0 && !trimmed.StartsWith(";"))
                        {
                            List<string> replacementLines;
                            bool purgeChanged;
                            bool extrusionChanged;
                            bool arcChanged;
                            bool m83Changed;

                            if (TryConvertLine(
                                lineText,
                                inStartupBlock,
                                settings,
                                ref isRelativeExtrusion,
                                ref curX,
                                ref curY,
                                ref curZ,
                                ref curE,
                                out replacementLines,
                                out purgeChanged,
                                out extrusionChanged,
                                out arcChanged,
                                out m83Changed))
                            {
                                for (int idx = 0; idx < replacementLines.Count; idx++)
                                {
                                    byte[] newBytes = utf8NoBom.GetBytes(replacementLines[idx]);
                                    output.Write(newBytes, 0, newBytes.Length);
                                    if (eolBytes.Length > 0)
                                    {
                                        output.Write(eolBytes, 0, eolBytes.Length);
                                    }
                                    else if (idx < replacementLines.Count - 1)
                                    {
                                        output.WriteByte((byte)'\n');
                                    }
                                }

                                if (purgeChanged) stats.PurgeLinesFixed++;
                                if (extrusionChanged) stats.ExtrusionLinesConverted++;
                                if (arcChanged) stats.ArcsLinearized++;
                                if (m83Changed) stats.M83ReplacedCount++;
                                stats.TotalModifiedLines++;
                                continue;
                            }
                        }

                        // Write unmodified line byte-for-byte
                        if (lineBytes.Length > 0)
                        {
                            output.Write(lineBytes, 0, lineBytes.Length);
                        }
                        if (eolBytes.Length > 0)
                        {
                            output.Write(eolBytes, 0, eolBytes.Length);
                        }
                    }
                }

                if (stats.TotalModifiedLines > 0)
                {
                    if (OverwriteOriginal)
                    {
                        File.Replace(tempPath, filePath, null);
                    }
                    else
                    {
                        string fixedName = Path.GetFileNameWithoutExtension(filePath) + "_fixed" + Path.GetExtension(filePath);
                        string fixedPath = Path.Combine(directory, fixedName);
                        if (File.Exists(fixedPath))
                        {
                            File.Delete(fixedPath);
                        }
                        File.Move(tempPath, fixedPath);
                    }
                }
                else
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
                throw;
            }

            return stats;
        }

        // Analyzes and converts a single executable G-code line (M83->M82, G2/G3->G1, purge shift, decimal normalization)
        private static bool TryConvertLine(
            string line,
            bool inStartupBlock,
            AppSettings settings,
            ref bool isRelativeExtrusion,
            ref double curX,
            ref double curY,
            ref double curZ,
            ref decimal curE,
            out List<string> outputLines,
            out bool purgeChanged,
            out bool extrusionChanged,
            out bool arcChanged,
            out bool m83Changed)
        {
            outputLines = null;
            purgeChanged = false;
            extrusionChanged = false;
            arcChanged = false;
            m83Changed = false;

            int commentIndex = line.IndexOf(';');
            string codePart = commentIndex >= 0 ? line.Substring(0, commentIndex) : line;
            string commentPart = commentIndex >= 0 ? line.Substring(commentIndex) : string.Empty;

            // 1. M83 -> M82 (relative to absolute extrusion)
            if (M83Regex.IsMatch(codePart))
            {
                isRelativeExtrusion = true;
                codePart = M83Regex.Replace(codePart, "$1M82", 1);
                m83Changed = true;
                outputLines = new List<string>(1);
                outputLines.Add(codePart + commentPart);
                return true;
            }

            // 2. M82 (explicit absolute extrusion)
            if (M82Regex.IsMatch(codePart))
            {
                isRelativeExtrusion = false;
                return false;
            }

            // 3. G17 (plane selection for arcs) -> comment out when arc linearization is enabled
            if (settings.EnableArcFix && G17Regex.IsMatch(codePart))
            {
                arcChanged = true;
                outputLines = new List<string>(1);
                outputLines.Add("; " + line);
                return true;
            }

            // 4. G92 (position/extruder reset)
            if (G92Regex.IsMatch(codePart))
            {
                foreach (Match pm in ParamRegex.Matches(codePart))
                {
                    string axis = pm.Groups[1].Value.ToUpperInvariant();
                    string valStr = pm.Groups[2].Value;
                    if (axis == "E")
                    {
                        decimal eVal;
                        if (decimal.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out eVal))
                        {
                            curE = eVal;
                        }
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

            // 5. G2 / G3 / G02 / G03 Arc Linearization (when enabled)
            Match arcMatch = G23Regex.Match(codePart);
            if (settings.EnableArcFix && arcMatch.Success)
            {
                bool isClockwise = (arcMatch.Groups[1].Value == "2");
                outputLines = LinearizeArcCommand(
                    codePart,
                    commentPart,
                    isClockwise,
                    isRelativeExtrusion,
                    ref curX,
                    ref curY,
                    ref curZ,
                    ref curE,
                    out extrusionChanged);
                arcChanged = true;
                return true;
            }

            // 6. Standard G0 / G1 (or G2/G3 if arc fix is disabled)
            if (!GMoveAnyRegex.IsMatch(codePart))
            {
                return false;
            }

            bool lineModified = false;

            // 6a. Startup Purge Line X/Y boundary fix (ONLY in startup block, ONLY G0/G1, ONLY if enabled)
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
                    if (!decimal.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                    {
                        return m.Value;
                    }

                    if (Math.Abs(val) > maxAllowed)
                    {
                        decimal newVal;
                        if (val > 0m)
                        {
                            newVal = val - shiftAmount;
                            if (newVal > maxAllowed) newVal = maxAllowed;
                        }
                        else
                        {
                            newVal = val + shiftAmount;
                            if (newVal < -maxAllowed) newVal = -maxAllowed;
                        }

                        localPurgeChanged = true;
                        return axis + newVal.ToString("0.#####", CultureInfo.InvariantCulture);
                    }

                    return m.Value;
                });

                if (localPurgeChanged)
                {
                    purgeChanged = true;
                    lineModified = true;
                }
            }

            // 6b. Extrusion E conversion (M83 -> M82) and leading-zero normalization for E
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
                    if (!decimal.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                    {
                        return m.Value;
                    }

                    if (relMode)
                    {
                        accE += val;
                        string formatted = accE.ToString("0.#####", CultureInfo.InvariantCulture);
                        if (!string.Equals(numStr, formatted, StringComparison.Ordinal))
                        {
                            localExtrusionChanged = true;
                        }
                        return axis + formatted;
                    }
                    else
                    {
                        accE = val;
                        if (numStr.StartsWith(".") || numStr.StartsWith("-.") || numStr.StartsWith("+."))
                        {
                            string formatted = val.ToString("0.#####", CultureInfo.InvariantCulture);
                            localExtrusionChanged = true;
                            return axis + formatted;
                        }
                        return m.Value;
                    }
                });

                curE = accE;
                if (localExtrusionChanged)
                {
                    extrusionChanged = true;
                    lineModified = true;
                }
            }

            // 6c. Normalize shorthand decimals (.2 -> 0.2, -.5 -> -0.5) on X, Y, Z, I, J, R, F
            if (LeadingDotRegex.IsMatch(codePart))
            {
                codePart = LeadingDotRegex.Replace(codePart, delegate(Match m)
                {
                    string axis = m.Groups[1].Value;
                    string sign = m.Groups[2].Value;
                    string frac = m.Groups[3].Value;
                    if (sign == "+") sign = string.Empty;
                    return axis + sign + "0" + frac;
                });
                lineModified = true;
            }

            // 6d. Update tracked X, Y, Z coordinates for subsequent arc calculations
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

        // Converts a G2/G3 arc command (I/J or R format) into smooth G1 linear segments with radius interpolation
        private static List<string> LinearizeArcCommand(
            string codePart,
            string commentPart,
            bool isClockwise,
            bool isRelativeExtrusion,
            ref double curX,
            ref double curY,
            ref double curZ,
            ref decimal curE,
            out bool extrusionChanged)
        {
            extrusionChanged = false;
            List<string> lines = new List<string>();

            bool hasX = false, hasY = false, hasZ = false, hasI = false, hasJ = false, hasR = false, hasE = false, hasF = false;
            double targetX = curX;
            double targetY = curY;
            double targetZ = curZ;
            double iVal = 0.0;
            double jVal = 0.0;
            double rVal = 0.0;
            decimal eParam = 0m;
            string fStr = string.Empty;

            foreach (Match pm in ParamRegex.Matches(codePart))
            {
                string axis = pm.Groups[1].Value.ToUpperInvariant();
                string valStr = pm.Groups[2].Value;

                if (axis == "E")
                {
                    decimal ev;
                    if (decimal.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out ev))
                    {
                        hasE = true;
                        eParam = ev;
                    }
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

            // Compute target absolute E
            decimal startE = curE;
            decimal targetE = curE;
            if (hasE)
            {
                if (isRelativeExtrusion)
                {
                    targetE = startE + eParam;
                    extrusionChanged = true;
                }
                else
                {
                    targetE = eParam;
                }
            }

            // Case 1: Spiral Z-hop (no X, no Y, no E, only Z + I/J) -> convert to vertical G1 Z move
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

            // Convert R-format arc to I/J offsets if I/J are absent
            if (!hasI && !hasJ && hasR && Math.Abs(rVal) > 1e-6)
            {
                double dx = targetX - curX;
                double dy = targetY - curY;
                double d2 = dx * dx + dy * dy;
                double d = Math.Sqrt(d2);
                if (d > 1e-6)
                {
                    double h2 = rVal * rVal - (d2 * 0.25);
                    if (h2 < 0.0) h2 = 0.0;
                    double h = Math.Sqrt(h2);
                    double sign = (isClockwise ? -1.0 : 1.0) * (rVal < 0.0 ? -1.0 : 1.0);
                    iVal = dx * 0.5 - (dy * h / d) * sign;
                    jVal = dy * 0.5 + (dx * h / d) * sign;
                    hasI = true;
                    hasJ = true;
                }
            }

            double startRadius = Math.Sqrt(iVal * iVal + jVal * jVal);
            double chordLength = Math.Sqrt((targetX - curX) * (targetX - curX) + (targetY - curY) * (targetY - curY));

            // Case 2: Degenerate arc or near-straight chord on huge radius -> single G1 move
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

                curX = targetX;
                curY = targetY;
                curZ = targetZ;
                curE = targetE;
                return lines;
            }

            // Case 3: Standard planar/helical arc -> subdivide with start-to-end radius interpolation
            double cx = curX + iVal;
            double cy = curY + jVal;
            double endRadius = Math.Sqrt((targetX - cx) * (targetX - cx) + (targetY - cy) * (targetY - cy));

            double startAngle = Math.Atan2(curY - cy, curX - cx);
            double endAngle = Math.Atan2(targetY - cy, targetX - cx);
            double sweep = endAngle - startAngle;

            bool isFullCircle = (chordLength < 1e-4);
            const double angleEps = 1e-7;

            if (isFullCircle)
            {
                sweep = isClockwise ? (-2.0 * Math.PI) : (2.0 * Math.PI);
            }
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

            double avgRadius = 0.5 * (startRadius + endRadius);
            double arcLength = avgRadius * Math.Abs(sweep);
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

                if (k == steps)
                {
                    xk = targetX;
                    yk = targetY;
                    zk = targetZ;
                    ek = targetE;
                }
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
                sb.Append("G1");
                sb.Append(" X").Append(xk.ToString("0.###", CultureInfo.InvariantCulture));
                sb.Append(" Y").Append(yk.ToString("0.###", CultureInfo.InvariantCulture));
                if (hasZ) sb.Append(" Z").Append(zk.ToString("0.#####", CultureInfo.InvariantCulture));
                if (hasE) sb.Append(" E").Append(ek.ToString("0.#####", CultureInfo.InvariantCulture));
                if (k == 1 && hasF) sb.Append(" F").Append(fStr);
                if (k == steps && commentPart.Length > 0) sb.Append(commentPart);

                lines.Add(sb.ToString());
            }

            curX = targetX;
            curY = targetY;
            curZ = targetZ;
            curE = targetE;
            return lines;
        }

        // Reads a single line from stream while preserving exact line bytes and exact EOL sequence (CRLF or LF)
        private static bool ReadRawLine(Stream stream, out byte[] lineBytes, out byte[] eolBytes)
        {
            List<byte> buffer = new List<byte>(128);
            int b = stream.ReadByte();

            if (b == -1)
            {
                lineBytes = new byte[0];
                eolBytes = new byte[0];
                return false;
            }

            while (b != -1)
            {
                if (b == '\r')
                {
                    int next = stream.ReadByte();
                    if (next == '\n')
                    {
                        lineBytes = buffer.ToArray();
                        eolBytes = new byte[] { (byte)'\r', (byte)'\n' };
                        return true;
                    }
                    else
                    {
                        if (next != -1)
                        {
                            stream.Position -= 1;
                        }
                        lineBytes = buffer.ToArray();
                        eolBytes = new byte[] { (byte)'\r' };
                        return true;
                    }
                }
                else if (b == '\n')
                {
                    lineBytes = buffer.ToArray();
                    eolBytes = new byte[] { (byte)'\n' };
                    return true;
                }

                buffer.Add((byte)b);
                b = stream.ReadByte();
            }

            lineBytes = buffer.ToArray();
            eolBytes = new byte[0];
            return true;
        }
    }

    // ========================================================================
    // Main GUI Window (Language, Settings & Help Menus + Drop Zone + Convert)
    // ========================================================================
    internal class MainForm : Form
    {
        private ToolStripMenuItem languageMenuItem;
        private ToolStripMenuItem langEnItem;
        private ToolStripMenuItem langRuItem;
        private ToolStripMenuItem settingsMenuItem;
        private ToolStripMenuItem helpMenuItem;

        private Panel dropPanel;
        private Label dropLabel;
        private Button convertButton;
        private string selectedFilePath;
        private bool isDragHover;

        public MainForm()
        {
            InitializeUI();
            TryApplySystemPrinterIcon();
            ApplyLanguage();
        }

        private void InitializeUI()
        {
            this.ClientSize = new Size(480, 320);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = Color.FromArgb(245, 246, 248);

            MenuStrip menuStrip = new MenuStrip();
            menuStrip.BackColor = Color.White;

            languageMenuItem = new ToolStripMenuItem("Language");

            langEnItem = new ToolStripMenuItem("English");
            langEnItem.Click += delegate(object sender, EventArgs e)
            {
                SwitchLanguage(false);
            };

            langRuItem = new ToolStripMenuItem("Русский");
            langRuItem.Click += delegate(object sender, EventArgs e)
            {
                SwitchLanguage(true);
            };

            languageMenuItem.DropDownItems.Add(langEnItem);
            languageMenuItem.DropDownItems.Add(langRuItem);

            settingsMenuItem = new ToolStripMenuItem();
            settingsMenuItem.Click += delegate(object sender, EventArgs e)
            {
                using (SettingsForm settingsForm = new SettingsForm(this.Icon))
                {
                    settingsForm.ShowDialog(this);
                }
            };

            helpMenuItem = new ToolStripMenuItem();
            helpMenuItem.Click += delegate(object sender, EventArgs e)
            {
                using (HelpForm helpForm = new HelpForm(this.Icon))
                {
                    helpForm.ShowDialog(this);
                }
            };

            menuStrip.Items.Add(languageMenuItem);
            menuStrip.Items.Add(settingsMenuItem);
            menuStrip.Items.Add(helpMenuItem);
            this.MainMenuStrip = menuStrip;
            this.Controls.Add(menuStrip);

            dropPanel = new Panel();
            dropPanel.Location = new Point(20, 42);
            dropPanel.Size = new Size(440, 180);
            dropPanel.BackColor = Color.White;
            dropPanel.AllowDrop = true;
            dropPanel.Cursor = Cursors.Hand;
            dropPanel.Paint += DropPanel_Paint;
            dropPanel.DragEnter += DropPanel_DragEnter;
            dropPanel.DragLeave += DropPanel_DragLeave;
            dropPanel.DragDrop += DropPanel_DragDrop;
            dropPanel.Click += DropPanel_Click;

            dropLabel = new Label();
            dropLabel.Dock = DockStyle.Fill;
            dropLabel.TextAlign = ContentAlignment.MiddleCenter;
            dropLabel.Font = new Font("Segoe UI", 10.5F, FontStyle.Regular);
            dropLabel.ForeColor = Color.FromArgb(70, 75, 85);
            dropLabel.Padding = new Padding(16);
            dropLabel.Click += DropPanel_Click;

            dropPanel.Controls.Add(dropLabel);
            this.Controls.Add(dropPanel);

            convertButton = new Button();
            convertButton.Location = new Point(20, 238);
            convertButton.Size = new Size(440, 58);
            convertButton.Font = new Font("Segoe UI", 12F, FontStyle.Bold);
            convertButton.BackColor = Color.FromArgb(0, 120, 215);
            convertButton.ForeColor = Color.White;
            convertButton.FlatStyle = FlatStyle.Flat;
            convertButton.FlatAppearance.BorderSize = 0;
            convertButton.Cursor = Cursors.Hand;
            convertButton.Enabled = false;
            convertButton.Click += ConvertButton_Click;

            this.Controls.Add(convertButton);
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
            settingsMenuItem.Text = Strings.MenuSettings;
            helpMenuItem.Text = Strings.MenuHelp;
            convertButton.Text = Strings.BtnConvert;

            langEnItem.Checked = !Program.IsRussian;
            langRuItem.Checked = Program.IsRussian;

            if (string.IsNullOrEmpty(selectedFilePath))
            {
                dropLabel.ForeColor = Color.FromArgb(70, 75, 85);
                dropLabel.Text = Strings.DropZonePrompt;
            }
            else
            {
                dropLabel.ForeColor = Color.FromArgb(25, 30, 35);
                dropLabel.Text = string.Format("{0}\n\n{1}", Strings.DropZoneSelectedPrefix, Path.GetFileName(selectedFilePath));
            }
        }

        private void TryApplySystemPrinterIcon()
        {
            Icon printerIcon = SystemIconHelper.GetPrinterIcon();
            if (printerIcon != null)
            {
                this.Icon = printerIcon;
            }
        }

        private void DropPanel_Paint(object sender, PaintEventArgs e)
        {
            Color borderColor = isDragHover
                ? Color.FromArgb(0, 120, 215)
                : (string.IsNullOrEmpty(selectedFilePath) ? Color.FromArgb(180, 186, 196) : Color.FromArgb(40, 167, 69));

            using (Pen pen = new Pen(borderColor, 2f))
            {
                pen.DashStyle = DashStyle.Dash;
                Rectangle rect = new Rectangle(2, 2, dropPanel.Width - 5, dropPanel.Height - 5);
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
                    dropPanel.BackColor = Color.FromArgb(235, 245, 255);
                    dropPanel.Invalidate();
                    return;
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private void DropPanel_DragLeave(object sender, EventArgs e)
        {
            isDragHover = false;
            dropPanel.BackColor = Color.White;
            dropPanel.Invalidate();
        }

        private void DropPanel_DragDrop(object sender, DragEventArgs e)
        {
            isDragHover = false;
            dropPanel.BackColor = Color.White;

            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                SetSelectedFile(files[0]);
            }
        }

        private void DropPanel_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = Strings.OpenDialogFilter;
                ofd.Title = Strings.OpenDialogTitle;
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    SetSelectedFile(ofd.FileName);
                }
            }
        }

        private void SetSelectedFile(string path)
        {
            if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".gcode", StringComparison.OrdinalIgnoreCase))
            {
                SystemSounds.Hand.Play();
                MessageBox.Show(Strings.MsgInvalidFile, Strings.TitleError, MessageBoxButtons.OK, MessageBoxIcon.Error);
                dropPanel.Invalidate();
                return;
            }

            selectedFilePath = path;
            dropLabel.ForeColor = Color.FromArgb(25, 30, 35);
            dropLabel.Text = string.Format("{0}\n\n{1}", Strings.DropZoneSelectedPrefix, Path.GetFileName(path));
            convertButton.Enabled = true;
            dropPanel.Invalidate();
        }

        private void ConvertButton_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(selectedFilePath))
            {
                return;
            }

            Program.RunSingleFileWithMessageBox(selectedFilePath, true);
        }
    }

    // ========================================================================
    // Settings Dialog (Bilingual, Persisted to HKCU Registry)
    // ========================================================================
    internal class SettingsForm : Form
    {
        private CheckBox chkEnablePurgeFix;
        private CheckBox chkEnableArcFix;
        private NumericUpDown numShiftMm;
        private Label lblShiftHint;
        private AppSettings settings;

        public SettingsForm(Icon parentIcon)
        {
            settings = AppSettings.Load();
            InitializeUI(parentIcon);
        }

        private void InitializeUI(Icon parentIcon)
        {
            this.Text = Strings.SettingsWindowTitle;
            this.ClientSize = new Size(440, 240);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = Color.FromArgb(245, 246, 248);
            if (parentIcon != null)
            {
                this.Icon = parentIcon;
            }

            ToolTip toolTip = new ToolTip();
            toolTip.AutoPopDelay = 12000;
            toolTip.InitialDelay = 200;

            chkEnablePurgeFix = new CheckBox();
            chkEnablePurgeFix.Text = Strings.SettingsEnablePurgeFix;
            chkEnablePurgeFix.Location = new Point(20, 20);
            chkEnablePurgeFix.Size = new Size(360, 24);
            chkEnablePurgeFix.Checked = settings.EnablePurgeFix;
            chkEnablePurgeFix.CheckedChanged += delegate(object sender, EventArgs e)
            {
                numShiftMm.Enabled = chkEnablePurgeFix.Checked;
            };
            this.Controls.Add(chkEnablePurgeFix);

            Button btnInfo = new Button();
            btnInfo.Text = "?";
            btnInfo.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btnInfo.Size = new Size(26, 26);
            btnInfo.Location = new Point(392, 18);
            btnInfo.Cursor = Cursors.Help;
            toolTip.SetToolTip(btnInfo, Strings.SettingsPurgeTooltip);
            btnInfo.Click += delegate(object sender, EventArgs e)
            {
                MessageBox.Show(
                    Strings.SettingsPurgeTooltip,
                    Strings.SettingsWindowTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            };
            this.Controls.Add(btnInfo);

            Label lblShift = new Label();
            lblShift.Text = Strings.SettingsShiftLabel;
            lblShift.Location = new Point(20, 58);
            lblShift.Size = new Size(290, 24);
            lblShift.TextAlign = ContentAlignment.MiddleLeft;
            this.Controls.Add(lblShift);

            numShiftMm = new NumericUpDown();
            numShiftMm.Location = new Point(318, 57);
            numShiftMm.Size = new Size(100, 26);
            numShiftMm.DecimalPlaces = 1;
            numShiftMm.Increment = 0.5m;
            numShiftMm.Minimum = 0.0m;
            numShiftMm.Maximum = 30.0m;
            numShiftMm.Value = settings.PurgeShiftMm;
            numShiftMm.Enabled = settings.EnablePurgeFix;
            numShiftMm.ValueChanged += delegate(object sender, EventArgs e)
            {
                UpdateHintLabel();
            };
            this.Controls.Add(numShiftMm);

            lblShiftHint = new Label();
            lblShiftHint.Location = new Point(20, 90);
            lblShiftHint.Size = new Size(400, 32);
            lblShiftHint.ForeColor = Color.FromArgb(90, 95, 105);
            lblShiftHint.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            this.Controls.Add(lblShiftHint);
            UpdateHintLabel();

            chkEnableArcFix = new CheckBox();
            chkEnableArcFix.Text = Strings.SettingsEnableArcFix;
            chkEnableArcFix.Location = new Point(20, 134);
            chkEnableArcFix.Size = new Size(360, 24);
            chkEnableArcFix.Checked = settings.EnableArcFix;
            this.Controls.Add(chkEnableArcFix);

            Button btnArcInfo = new Button();
            btnArcInfo.Text = "?";
            btnArcInfo.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btnArcInfo.Size = new Size(26, 26);
            btnArcInfo.Location = new Point(392, 132);
            btnArcInfo.Cursor = Cursors.Help;
            toolTip.SetToolTip(btnArcInfo, Strings.SettingsArcTooltip);
            btnArcInfo.Click += delegate(object sender, EventArgs e)
            {
                MessageBox.Show(
                    Strings.SettingsArcTooltip,
                    Strings.SettingsWindowTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            };
            this.Controls.Add(btnArcInfo);

            Button btnSave = new Button();
            btnSave.Text = Strings.BtnSave;
            btnSave.Size = new Size(100, 32);
            btnSave.Location = new Point(210, 188);
            btnSave.BackColor = Color.FromArgb(0, 120, 215);
            btnSave.ForeColor = Color.White;
            btnSave.FlatStyle = FlatStyle.Flat;
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Cursor = Cursors.Hand;
            btnSave.Click += delegate(object sender, EventArgs e)
            {
                settings.EnablePurgeFix = chkEnablePurgeFix.Checked;
                settings.PurgeShiftMm = numShiftMm.Value;
                settings.EnableArcFix = chkEnableArcFix.Checked;
                settings.Save();
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnSave);

            Button btnCancel = new Button();
            btnCancel.Text = Strings.BtnCancel;
            btnCancel.Size = new Size(100, 32);
            btnCancel.Location = new Point(318, 188);
            btnCancel.Click += delegate(object sender, EventArgs e)
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };
            this.Controls.Add(btnCancel);

            this.AcceptButton = btnSave;
            this.CancelButton = btnCancel;
        }

        private void UpdateHintLabel()
        {
            decimal resultingCoord = 110.0m - numShiftMm.Value;
            lblShiftHint.Text = string.Format(
                Strings.SettingsShiftHintFormat,
                resultingCoord.ToString("0.#", CultureInfo.InvariantCulture));
        }
    }

    // ========================================================================
    // Embedded Bilingual Help Window (Styled HTML Viewer)
    // ========================================================================
    internal class HelpForm : Form
    {
        private WebBrowser browser;
        private Button langToggleButton;
        private Button closeButton;
        private bool showRussian;

        public HelpForm(Icon parentIcon)
        {
            showRussian = Program.IsRussian;
            this.ClientSize = new Size(640, 560);
            this.MinimumSize = new Size(480, 400);
            this.StartPosition = FormStartPosition.CenterParent;
            if (parentIcon != null)
            {
                this.Icon = parentIcon;
            }

            browser = new WebBrowser();
            browser.Dock = DockStyle.Fill;
            browser.IsWebBrowserContextMenuEnabled = false;
            browser.AllowWebBrowserDrop = false;
            browser.WebBrowserShortcutsEnabled = false;

            Panel bottomPanel = new Panel();
            bottomPanel.Dock = DockStyle.Bottom;
            bottomPanel.Height = 46;
            bottomPanel.BackColor = Color.FromArgb(240, 240, 240);

            langToggleButton = new Button();
            langToggleButton.Size = new Size(135, 28);
            langToggleButton.Location = new Point(12, 9);
            langToggleButton.Click += delegate(object sender, EventArgs e)
            {
                showRussian = !showRussian;
                UpdateContent();
            };

            closeButton = new Button();
            closeButton.Size = new Size(90, 28);
            closeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            closeButton.Location = new Point(bottomPanel.Width - 102, 9);
            closeButton.Click += delegate(object sender, EventArgs e) { this.Close(); };

            bottomPanel.Controls.Add(langToggleButton);
            bottomPanel.Controls.Add(closeButton);

            this.Controls.Add(browser);
            this.Controls.Add(bottomPanel);

            UpdateContent();
        }

        private void UpdateContent()
        {
            this.Text = showRussian ? "Помощь — Flash Decompiler" : "Help — Flash Decompiler";
            langToggleButton.Text = showRussian ? "Switch to English" : "На русском";
            closeButton.Text = showRussian ? "Закрыть" : "Close";
            browser.DocumentText = showRussian ? Strings.HelpHtmlRu : Strings.HelpHtmlEn;
        }
    }

    // ========================================================================
    // Windows Stock Icon Helper (Modern Windows 10/11 Printer Icon)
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

        [DllImport("shell32.dll", SetLastError = false)]
        private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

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
            catch
            {
                // Fallback gracefully if icon extraction fails
            }
            return null;
        }
    }

    // ========================================================================
    // Bilingual Localization Strings (Auto-selected or Manually Switched)
    // ========================================================================
    internal static class Strings
    {
        public static string AppTitle
        {
            get
            {
                return Program.IsRussian
                    ? "Flash Decompiler — Конвертер G-кода (Flash Studio -> FlashPrint 5)"
                    : "Flash Decompiler — G-Code Converter (Flash Studio -> FlashPrint 5)";
            }
        }

        public static string MenuSettings
        {
            get { return Program.IsRussian ? "Настройки" : "Settings"; }
        }

        public static string MenuHelp
        {
            get { return Program.IsRussian ? "Помощь (?)" : "Help (?)"; }
        }

        public static string SettingsWindowTitle
        {
            get { return Program.IsRussian ? "Настройки — Flash Decompiler" : "Settings — Flash Decompiler"; }
        }

        public static string SettingsEnablePurgeFix
        {
            get
            {
                return Program.IsRussian
                    ? "Сдвигать координаты за пределами стола"
                    : "Shift out-of-bounds coordinates inward";
            }
        }

        public static string SettingsPurgeTooltip
        {
            get
            {
                return Program.IsRussian
                    ? "Эта опция нужна в основном для стартовой линии прочистки сопла (Purge Line), которую Flash Studio строит на самом краю стола (-110..+110 мм). Сдвиг применяется ТОЛЬКО к стартовому блоку и не затрагивает геометрию самой 3D-модели."
                    : "This option is mainly needed for the startup nozzle purge line placed at the bed edge (-110..+110 mm) by Flash Studio. The shift applies ONLY to the startup block and never moves your 3D model geometry.";
            }
        }

        public static string SettingsEnableArcFix
        {
            get
            {
                return Program.IsRussian
                    ? "Конвертировать дуги G2/G3 в линии G1"
                    : "Convert G2/G3 arcs to G1 segments";
            }
        }

        public static string SettingsArcTooltip
        {
            get
            {
                return Program.IsRussian
                    ? "FlashPrint 5 не понимает команды круговых дуг G2/G3 (опция Arc Fitting) и рисует прямые линии насквозь через круглые детали. Эта опция разбивает дуги на плавные отрезки G1 (~0.35 мм) и упрощает спиральный Z-hop."
                    : "FlashPrint 5 does not support G2/G3 arc commands (Arc Fitting) and draws straight chords across cylindrical parts. This option subdivides arcs into smooth ~0.35 mm G1 segments and simplifies spiral Z-hops.";
            }
        }

        public static string SettingsShiftLabel
        {
            get
            {
                return Program.IsRussian
                    ? "Сдвиг стартовой линии к центру (мм):"
                    : "Startup line inward shift (mm):";
            }
        }

        public static string SettingsShiftHintFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Крайние координаты -110 / +110 мм будут сдвинуты до -{0} / +{0} мм.\nНастройки сохраняются в реестре Windows для текущего пользователя."
                    : "Edge coordinates -110 / +110 mm will be shifted to -{0} / +{0} mm.\nSettings are saved in the Windows Registry for the current user.";
            }
        }

        public static string BtnSave
        {
            get { return Program.IsRussian ? "Сохранить" : "Save"; }
        }

        public static string BtnCancel
        {
            get { return Program.IsRussian ? "Отмена" : "Cancel"; }
        }

        public static string DropZonePrompt
        {
            get
            {
                return Program.IsRussian
                    ? "Перетащите файл .gcode сюда\n(или нажмите, чтобы выбрать)\n\nКонвертация Flash Studio / Orca -> FlashPrint 5"
                    : "Drag & drop .gcode file here\n(or click to browse)\n\nConvert Flash Studio / Orca -> FlashPrint 5";
            }
        }

        public static string DropZoneSelectedPrefix
        {
            get { return Program.IsRussian ? "Выбран файл для конвертации:" : "Selected file for conversion:"; }
        }

        public static string BtnConvert
        {
            get { return Program.IsRussian ? "Конвертировать" : "Convert"; }
        }

        public static string OpenDialogTitle
        {
            get { return Program.IsRussian ? "Выберите файл G-кода" : "Select a G-Code file"; }
        }

        public static string OpenDialogFilter
        {
            get
            {
                return Program.IsRussian
                    ? "Файлы G-кода (*.gcode)|*.gcode|Все файлы (*.*)|*.*"
                    : "G-Code files (*.gcode)|*.gcode|All files (*.*)|*.*";
            }
        }

        public static string TitleDone
        {
            get { return Program.IsRussian ? "Flash Decompiler — Готово" : "Flash Decompiler — Done"; }
        }

        public static string TitleNoChanges
        {
            get { return Program.IsRussian ? "Flash Decompiler — Без изменений" : "Flash Decompiler — No Changes"; }
        }

        public static string TitleError
        {
            get { return Program.IsRussian ? "Flash Decompiler — Ошибка" : "Flash Decompiler — Error"; }
        }

        public static string MsgSuccessFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Конвертация успешно завершена.\n\nИсправлено строк стартовой линии: {0}\nСконвертировано строк экструзии (M83 -> M82): {1}\nЛинеаризовано дуг (G2/G3 -> G1): {2}\nВсего изменено строк: {3}\n\nТеперь файл можно открывать и печатать в FlashPrint 5."
                    : "Conversion completed successfully.\n\nStartup purge lines fixed: {0}\nExtrusion lines converted (M83 -> M82): {1}\nArcs linearized (G2/G3 -> G1): {2}\nTotal modified lines: {3}\n\nYou can now open and print the file in FlashPrint 5.";
            }
        }

        public static string MsgNoChanges
        {
            get
            {
                return Program.IsRussian
                    ? "Файл уже совместим с FlashPrint 5 (нарушений границ, относительной экструзии M83 и дуг G2/G3 не найдено). Файл не изменялся."
                    : "The file is already compatible with FlashPrint 5 (no boundary issues, M83 relative extrusion, or G2/G3 arcs found). The file was not modified.";
            }
        }

        public static string MsgInvalidFile
        {
            get
            {
                return Program.IsRussian
                    ? "Неверный тип файла. Выберите или перетащите файл с расширением .gcode."
                    : "Invalid file type. Please select or drag a file with the .gcode extension.";
            }
        }

        public static string MsgAccessErrorFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Не удалось обработать файл {0}. Проверьте, не открыт ли он в другой программе."
                    : "Failed to process file {0}. Please check if it is open in another program.";
            }
        }

        public const string HelpHtmlRu = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
body { font-family: 'Segoe UI', sans-serif; font-size: 13px; color: #222; line-height: 1.5; margin: 16px; }
h1 { font-size: 17px; color: #0078D7; margin-top: 0; border-bottom: 1px solid #ddd; padding-bottom: 6px; }
h2 { font-size: 14px; color: #222; margin-top: 16px; margin-bottom: 6px; }
ul { margin-top: 4px; padding-left: 20px; }
li { margin-bottom: 6px; }
code { background: #f3f4f6; padding: 2px 5px; border-radius: 3px; font-family: Consolas, monospace; font-size: 12px; }
.box { background: #f0f7ff; border-left: 3px solid #0078D7; padding: 8px 12px; margin: 10px 0; }
</style></head><body>
<h1>Flash Decompiler — Конвертер G-кода (v1.8)</h1>
<p>Утилита преобразует файлы <code>.gcode</code>, экспортированные из <b>Flash Studio Desktop (Orca-FlashForge)</b> и других современных слайсеров, в формат, полностью совместимый с программой <b>FlashPrint 5</b>.</p>

<h2>Что именно исправляет программа</h2>
<ul>
  <li><b>1. Ошибка выхода за пределы стола (Purge Line):</b><br>
  Сдвигает крайние координаты стартовой линии прочистки сопла к центру на заданное в меню <b>Настройки</b> расстояние (по умолчанию 10 мм &rarr; до <code>&plusmn;100 мм</code>), не затрагивая геометрию самой детали.</li>

  <li><b>2. Конвертация экструзии (M83 &rarr; M82):</b><br>
  Заменяет относительную экструзию <code>M83</code> на абсолютную <code>M82</code> с точным пересчётом всех значений <code>E</code> (с учётом сбросов <code>G92 E0</code>), чтобы FlashPrint 5 корректно показывал все линии и расход пластика.</li>

  <li><b>3. Линеаризация дуг (G2/G3 &rarr; G1):</b><br>
  FlashPrint 5 игнорирует параметры дуг <code>I/J</code> и проводит прямые хорды насквозь через круглые стенки. Программа разбивает команды <code>G2</code>/<code>G3</code> на плавные отрезки <code>G1</code> (~0.35 мм) с интерполяцией радиуса и пропорциональным распределением пластика, а спиральный Z-hop упрощает до вертикального подъёма.</li>

  <li><b>4. Нормализация дробных чисел:</b><br>
  Приводит короткую запись (<code>E.8</code>, <code>Z.2</code>) к строгому виду (<code>E0.8</code>, <code>Z0.2</code>).</li>
</ul>

<div class='box'>
  <b>Безопасность данных:</b> Комментарии, блок настроек (<code>CONFIG_BLOCK</code>), миниатюры (<code>THUMBNAIL_BLOCK</code>), кодировка UTF-8 и переносы строк сохраняются без изменений. Перезапись выполняется атомарно через временный файл.
</div>
</body></html>";

        public const string HelpHtmlEn = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
body { font-family: 'Segoe UI', sans-serif; font-size: 13px; color: #222; line-height: 1.5; margin: 16px; }
h1 { font-size: 17px; color: #0078D7; margin-top: 0; border-bottom: 1px solid #ddd; padding-bottom: 6px; }
h2 { font-size: 14px; color: #222; margin-top: 16px; margin-bottom: 6px; }
ul { margin-top: 4px; padding-left: 20px; }
li { margin-bottom: 6px; }
code { background: #f3f4f6; padding: 2px 5px; border-radius: 3px; font-family: Consolas, monospace; font-size: 12px; }
.box { background: #f0f7ff; border-left: 3px solid #0078D7; padding: 8px 12px; margin: 10px 0; }
</style></head><body>
<h1>Flash Decompiler — G-Code Converter (v1.8)</h1>
<p>This utility converts <code>.gcode</code> files exported from <b>Flash Studio Desktop (Orca-FlashForge)</b> and other modern slicers into a format fully compatible with <b>FlashPrint 5</b>.</p>

<h2>What This Tool Fixes</h2>
<ul>
  <li><b>1. Out-of-Bounds Purge Line Error:</b><br>
  Shifts out-of-bounds startup purge line coordinates inward by the distance configured in <b>Settings</b> (default 10 mm &rarr; <code>&plusmn;100 mm</code>), leaving model geometry untouched.</li>

  <li><b>2. Extrusion Conversion (M83 &rarr; M82):</b><br>
  Replaces relative extrusion (<code>M83</code>) with absolute extrusion (<code>M82</code>) and recalculates all <code>E</code> values (respecting <code>G92 E0</code> resets) so FlashPrint 5 displays all lines and accurate filament usage.</li>

  <li><b>3. Arc Linearization (G2/G3 &rarr; G1):</b><br>
  FlashPrint 5 ignores <code>I/J</code> arc parameters and draws straight chords across circular walls. This tool subdivides <code>G2</code>/<code>G3</code> arcs into smooth ~0.35 mm <code>G1</code> segments with radius interpolation and exact proportional extrusion, and simplifies spiral Z-hops into vertical moves.</li>

  <li><b>4. Decimal Number Normalization:</b><br>
  Normalizes shorthand decimals (<code>E.8</code>, <code>Z.2</code>) to strict format (<code>E0.8</code>, <code>Z0.2</code>).</li>
</ul>

<div class='box'>
  <b>Data Safety:</b> Comments, configuration blocks (<code>CONFIG_BLOCK</code>), thumbnails (<code>THUMBNAIL_BLOCK</code>), UTF-8 encoding, and original line endings are preserved verbatim. File replacement is performed atomically via a temporary file.
</div>
</body></html>";
    }
}
