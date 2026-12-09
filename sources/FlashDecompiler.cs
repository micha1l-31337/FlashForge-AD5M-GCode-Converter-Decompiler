/*
 * ============================================================================
 * Flash Decompiler — G-Code Converter (Flash Studio Desktop -> FlashPrint 5) v1.5
 * ============================================================================
 *
 * PURPOSE:
 *   This lightweight standalone Windows utility converts .gcode files exported
 *   from Flash Studio Desktop (Orca-FlashForge) into a format fully compatible
 *   with FlashPrint 5, fixing both build-plate boundary errors and missing
 *   preview/print lines caused by relative extrusion.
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
 *      inward by a user-defined offset (default 10.0 mm -> +/-100.0 mm) while
 *      preserving pass spacing and leaving model geometry untouched.
 *   2. Relative to Absolute Extrusion Conversion (M83 -> M82):
 *      FlashPrint 5 ignores M83 (relative extrusion) and interprets E values
 *      as absolute, causing missing lines, distorted preview, and wrong
 *      filament estimates. This tool replaces M83 with M82 and recalculates
 *      all E values across the executable G-code using high-precision decimal
 *      arithmetic, properly handling G92 E resets.
 *   3. Number Normalization:
 *      Adds leading zeros to shorthand decimals (e.g., .8 -> 0.8, -.8 -> -0.8)
 *      in G0-G3 movement commands for maximum compatibility with FlashPrint 5.
 *   4. Settings & Language Persistence:
 *      Saves user preferences (UI language, enable/disable purge shift, and
 *      shift distance) in the Windows Registry under
 *      HKEY_CURRENT_USER\Software\FlashDecompiler.
 *
 * USAGE:
 *   - Quick Mode: Drag and drop a .gcode file directly onto FlashDecompiler.exe
 *     (converts immediately without opening GUI, plays system sound, shows result,
 *     and exits automatically on OK).
 *   - GUI Mode: Double-click FlashDecompiler.exe, drop a .gcode file into the
 *     drop zone (or click to browse), and press Convert.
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
        private const string KeyLanguage = "Language";

        public bool EnablePurgeFix;
        public decimal PurgeShiftMm;
        public string Language; // "ru", "en", or empty (auto-detect OS locale)

        // Initializes settings with default values
        public AppSettings()
        {
            EnablePurgeFix = true;
            PurgeShiftMm = 10.0m; // Default 10 mm inward shift (-110 -> -100 mm)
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
        // Bed geometry constant (FlashForge Adventurer 5M: -110..+110 mm)
        private const decimal BedHalfSize = 110.0m;
        private static readonly bool OverwriteOriginal = true; // true = atomic overwrite, false = save as _fixed

        // Active UI language flag (loaded from Registry or auto-detected from OS locale)
        public static bool IsRussian =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

        // Compiled regular expressions for G-code parsing
        private static readonly Regex M83Regex = new Regex(@"^(\s*)M83(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex M82Regex = new Regex(@"^\s*M82(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G92Regex = new Regex(@"^\s*G92(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G01Regex = new Regex(@"^\s*G[01](?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GMoveAnyRegex = new Regex(@"^\s*G[0-3](?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex XYCoordRegex = new Regex(@"(?<![A-Za-z])([XY])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EParamRegex = new Regex(@"(?<![A-Za-z])([E])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LeadingDotRegex = new Regex(@"(?<![A-Za-z])([XYZIJRF])([+-]?)(\.\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Application entry point: loads saved language and runs headless conversion or opens the GUI
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Apply saved or system-detected UI language
            AppSettings initialSettings = AppSettings.Load();
            IsRussian = initialSettings.ResolveIsRussian();

            // Headless / Shortcut Drag-and-Drop Mode:
            // Convert immediately, play system sound, show diagnostic MessageBox, and exit automatically.
            if (args != null && args.Length > 0)
            {
                RunSingleFileWithMessageBox(args[0], true);
                return;
            }

            // GUI Mode: open the main window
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
                        string.Format(Strings.MsgSuccessFormat, stats.PurgeLinesFixed, stats.ExtrusionLinesConverted, stats.TotalModifiedLines),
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

        // Streams a .gcode file line by line, applies startup/extrusion conversions, and atomically writes the result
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
                    decimal currentE = 0m;

                    Encoding utf8NoBom = new UTF8Encoding(false);

                    byte[] lineBytes;
                    byte[] eolBytes;

                    while (ReadRawLine(input, out lineBytes, out eolBytes))
                    {
                        string lineText = utf8NoBom.GetString(lineBytes);
                        // Strip optional UTF-8 BOM on the first line for marker checks only
                        string cleanLine = lineText.TrimStart('\uFEFF');
                        string trimmed = cleanLine.TrimStart();

                        // Track configuration block boundaries
                        if (trimmed.StartsWith("; CONFIG_BLOCK_START", StringComparison.OrdinalIgnoreCase))
                        {
                            inConfigBlock = true;
                        }
                        else if (trimmed.StartsWith("; CONFIG_BLOCK_END", StringComparison.OrdinalIgnoreCase))
                        {
                            inConfigBlock = false;
                        }

                        // Track thumbnail block boundaries
                        if (trimmed.StartsWith("; THUMBNAIL_BLOCK_START", StringComparison.OrdinalIgnoreCase))
                        {
                            inThumbnailBlock = true;
                        }
                        else if (trimmed.StartsWith("; THUMBNAIL_BLOCK_END", StringComparison.OrdinalIgnoreCase))
                        {
                            inThumbnailBlock = false;
                        }

                        // Detect end of startup block ONLY outside config and thumbnail blocks
                        if (inStartupBlock && !inConfigBlock && !inThumbnailBlock &&
                            (trimmed.StartsWith(";LAYER_CHANGE", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("; filament start gcode", StringComparison.OrdinalIgnoreCase)))
                        {
                            inStartupBlock = false;
                        }

                        // Process executable G-code lines (non-comment, outside config and thumbnail blocks)
                        if (!inConfigBlock && !inThumbnailBlock && trimmed.Length > 0 && !trimmed.StartsWith(";"))
                        {
                            string newLineText;
                            bool purgeChanged;
                            bool extrusionChanged;
                            bool m83Changed;

                            if (TryConvertLine(
                                lineText,
                                inStartupBlock,
                                settings,
                                ref isRelativeExtrusion,
                                ref currentE,
                                out newLineText,
                                out purgeChanged,
                                out extrusionChanged,
                                out m83Changed))
                            {
                                byte[] newBytes = utf8NoBom.GetBytes(newLineText);
                                output.Write(newBytes, 0, newBytes.Length);
                                if (eolBytes.Length > 0)
                                {
                                    output.Write(eolBytes, 0, eolBytes.Length);
                                }

                                if (purgeChanged) stats.PurgeLinesFixed++;
                                if (extrusionChanged) stats.ExtrusionLinesConverted++;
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

        // Analyzes and converts a single executable G-code line (M83->M82, purge line shift, and decimal normalization)
        private static bool TryConvertLine(
            string line,
            bool inStartupBlock,
            AppSettings settings,
            ref bool isRelativeExtrusion,
            ref decimal currentE,
            out string resultLine,
            out bool purgeChanged,
            out bool extrusionChanged,
            out bool m83Changed)
        {
            resultLine = line;
            purgeChanged = false;
            extrusionChanged = false;
            m83Changed = false;

            // Split code and inline comment so comments are never altered
            int commentIndex = line.IndexOf(';');
            string codePart = commentIndex >= 0 ? line.Substring(0, commentIndex) : line;
            string commentPart = commentIndex >= 0 ? line.Substring(commentIndex) : string.Empty;

            // 1. Check for M83 (Switch to relative extrusion) -> Replace with M82
            if (M83Regex.IsMatch(codePart))
            {
                isRelativeExtrusion = true;
                codePart = M83Regex.Replace(codePart, "$1M82", 1);
                m83Changed = true;
                resultLine = codePart + commentPart;
                return true;
            }

            // 2. Check for M82 (Explicit absolute extrusion)
            if (M82Regex.IsMatch(codePart))
            {
                isRelativeExtrusion = false;
                return false;
            }

            // 3. Check for G92 (Reset extruder position, e.g., G92 E0)
            if (G92Regex.IsMatch(codePart))
            {
                Match eMatch = EParamRegex.Match(codePart);
                if (eMatch.Success)
                {
                    decimal resetVal;
                    if (decimal.TryParse(eMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out resetVal))
                    {
                        currentE = resetVal;
                    }
                }
                return false;
            }

            // 4. Process G0 / G1 / G2 / G3 movement commands
            if (!GMoveAnyRegex.IsMatch(codePart))
            {
                return false;
            }

            bool lineModified = false;

            // 4a. Startup Purge Line X/Y boundary fix (ONLY in startup block, ONLY G0/G1, ONLY if enabled)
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

                    // Trigger shift whenever the coordinate exceeds the configured safe limit (maxAllowed)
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

            // 4b. Extrusion E conversion (M83 -> M82) and leading-zero normalization for E
            if (EParamRegex.IsMatch(codePart))
            {
                bool localExtrusionChanged = false;
                bool relMode = isRelativeExtrusion;
                decimal accE = currentE;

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
                        // Normalize shorthand decimals like .8 or -.8
                        if (numStr.StartsWith(".") || numStr.StartsWith("-.") || numStr.StartsWith("+."))
                        {
                            string formatted = val.ToString("0.#####", CultureInfo.InvariantCulture);
                            localExtrusionChanged = true;
                            return axis + formatted;
                        }
                        return m.Value;
                    }
                });

                currentE = accE;
                if (localExtrusionChanged)
                {
                    extrusionChanged = true;
                    lineModified = true;
                }
            }

            // 4c. Normalize shorthand decimals (.2 -> 0.2, -.5 -> -0.5) on X, Y, Z, I, J, R, F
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

            if (lineModified)
            {
                resultLine = codePart + commentPart;
                return true;
            }

            return false;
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

        // Constructs the main application window and applies system icon and localization
        public MainForm()
        {
            InitializeUI();
            TryApplySystemPrinterIcon();
            ApplyLanguage();
        }

        // Creates and lays out all controls, menus, and event handlers of the main window
        private void InitializeUI()
        {
            this.ClientSize = new Size(480, 320);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = Color.FromArgb(245, 246, 248);

            // Top MenuStrip: Language | Settings (Настройки) | Help (?) (Помощь (?))
            MenuStrip menuStrip = new MenuStrip();
            menuStrip.BackColor = Color.White;

            // 1. Language dropdown (label always stays "Language")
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

            // 2. Settings menu item
            settingsMenuItem = new ToolStripMenuItem();
            settingsMenuItem.Click += delegate(object sender, EventArgs e)
            {
                using (SettingsForm settingsForm = new SettingsForm(this.Icon))
                {
                    settingsForm.ShowDialog(this);
                }
            };

            // 3. Help (?) menu item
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

            // Large Drag-and-Drop Zone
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

            // Large Convert Button (same width as drop zone, directly underneath)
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

        // Switches active UI language, persists the selection to Registry, and refreshes the window
        private void SwitchLanguage(bool russian)
        {
            Program.IsRussian = russian;
            AppSettings settings = AppSettings.Load();
            settings.Language = russian ? "ru" : "en";
            settings.Save();
            ApplyLanguage();
        }

        // Updates all visible text elements on the main window to match the currently active language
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

        // Loads and assigns the standard Windows printer stock icon to the window title bar
        private void TryApplySystemPrinterIcon()
        {
            Icon printerIcon = SystemIconHelper.GetPrinterIcon();
            if (printerIcon != null)
            {
                this.Icon = printerIcon;
            }
        }

        // Draws the dashed border around the drag-and-drop panel based on hover and selection state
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

        // Highlights the drop zone when a file is dragged over it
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

        // Restores the drop zone appearance when a dragged file leaves the panel
        private void DropPanel_DragLeave(object sender, EventArgs e)
        {
            isDragHover = false;
            dropPanel.BackColor = Color.White;
            dropPanel.Invalidate();
        }

        // Accepts the dropped file and passes it to SetSelectedFile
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

        // Opens a standard file browser dialog when the user clicks the drop zone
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

        // Validates that the selected path is an existing .gcode file and enables the Convert button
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

        // Runs conversion on the currently selected file when the Convert button is clicked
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
        private NumericUpDown numShiftMm;
        private Label lblShiftHint;
        private AppSettings settings;

        // Initializes the Settings dialog with current persisted preferences
        public SettingsForm(Icon parentIcon)
        {
            settings = AppSettings.Load();
            InitializeUI(parentIcon);
        }

        // Builds the controls for toggling and adjusting the startup purge line shift
        private void InitializeUI(Icon parentIcon)
        {
            this.Text = Strings.SettingsWindowTitle;
            this.ClientSize = new Size(440, 200);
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

            // Checkbox: Enable startup purge line shift
            chkEnablePurgeFix = new CheckBox();
            chkEnablePurgeFix.Text = Strings.SettingsEnablePurgeFix;
            chkEnablePurgeFix.Location = new Point(20, 22);
            chkEnablePurgeFix.Size = new Size(360, 24);
            chkEnablePurgeFix.Checked = settings.EnablePurgeFix;
            chkEnablePurgeFix.CheckedChanged += delegate(object sender, EventArgs e)
            {
                numShiftMm.Enabled = chkEnablePurgeFix.Checked;
            };
            this.Controls.Add(chkEnablePurgeFix);

            // Question mark (?) info button next to checkbox
            Button btnInfo = new Button();
            btnInfo.Text = "?";
            btnInfo.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btnInfo.Size = new Size(26, 26);
            btnInfo.Location = new Point(392, 20);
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

            // Shift distance label
            Label lblShift = new Label();
            lblShift.Text = Strings.SettingsShiftLabel;
            lblShift.Location = new Point(20, 66);
            lblShift.Size = new Size(290, 24);
            lblShift.TextAlign = ContentAlignment.MiddleLeft;
            this.Controls.Add(lblShift);

            // NumericUpDown for shift distance (mm)
            numShiftMm = new NumericUpDown();
            numShiftMm.Location = new Point(318, 65);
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

            // Dynamic preview hint (e.g., -110 mm -> -100.0 mm)
            lblShiftHint = new Label();
            lblShiftHint.Location = new Point(20, 100);
            lblShiftHint.Size = new Size(400, 32);
            lblShiftHint.ForeColor = Color.FromArgb(90, 95, 105);
            lblShiftHint.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            this.Controls.Add(lblShiftHint);
            UpdateHintLabel();

            // Save Button
            Button btnSave = new Button();
            btnSave.Text = Strings.BtnSave;
            btnSave.Size = new Size(100, 32);
            btnSave.Location = new Point(210, 150);
            btnSave.BackColor = Color.FromArgb(0, 120, 215);
            btnSave.ForeColor = Color.White;
            btnSave.FlatStyle = FlatStyle.Flat;
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Cursor = Cursors.Hand;
            btnSave.Click += delegate(object sender, EventArgs e)
            {
                settings.EnablePurgeFix = chkEnablePurgeFix.Checked;
                settings.PurgeShiftMm = numShiftMm.Value;
                settings.Save();
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnSave);

            // Cancel Button
            Button btnCancel = new Button();
            btnCancel.Text = Strings.BtnCancel;
            btnCancel.Size = new Size(100, 32);
            btnCancel.Location = new Point(318, 150);
            btnCancel.Click += delegate(object sender, EventArgs e)
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };
            this.Controls.Add(btnCancel);

            this.AcceptButton = btnSave;
            this.CancelButton = btnCancel;
        }

        // Updates the dynamic hint showing the resulting boundary coordinate after applying the shift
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

        // Initializes the embedded Help window in the active UI language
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

        // Renders the HTML documentation and updates dialog title and buttons for the selected help language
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

        // Extracts and clones the standard Windows stock printer icon via Shell32 WinAPI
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
        // Returns the localized main window title
        public static string AppTitle
        {
            get
            {
                return Program.IsRussian
                    ? "Flash Decompiler — Конвертер G-кода (Flash Studio -> FlashPrint 5)"
                    : "Flash Decompiler — G-Code Converter (Flash Studio -> FlashPrint 5)";
            }
        }

        // Returns the localized Settings menu item label
        public static string MenuSettings
        {
            get { return Program.IsRussian ? "Настройки" : "Settings"; }
        }

        // Returns the localized Help menu item label with question mark
        public static string MenuHelp
        {
            get { return Program.IsRussian ? "Помощь (?)" : "Help (?)"; }
        }

        // Returns the localized Settings dialog title
        public static string SettingsWindowTitle
        {
            get { return Program.IsRussian ? "Настройки — Flash Decompiler" : "Settings — Flash Decompiler"; }
        }

        // Returns the localized checkbox label for enabling purge line shifting
        public static string SettingsEnablePurgeFix
        {
            get
            {
                return Program.IsRussian
                    ? "Сдвигать координаты за пределами стола"
                    : "Shift out-of-bounds coordinates inward";
            }
        }

        // Returns the localized tooltip/explanation for the purge line shift option
        public static string SettingsPurgeTooltip
        {
            get
            {
                return Program.IsRussian
                    ? "Эта опция нужна в основном для стартовой линии прочистки сопла (Purge Line), которую Flash Studio строит на самом краю стола (-110..+110 мм). Сдвиг применяется ТОЛЬКО к стартовому блоку и не затрагивает геометрию самой 3D-модели. Вы можете отключить эту функцию, если она вам не нужна."
                    : "This option is mainly needed for the startup nozzle purge line placed at the bed edge (-110..+110 mm) by Flash Studio. The shift applies ONLY to the startup block and never moves your 3D model geometry. You can disable this feature if you do not need it.";
            }
        }

        // Returns the localized label for the numeric shift distance field
        public static string SettingsShiftLabel
        {
            get
            {
                return Program.IsRussian
                    ? "Сдвиг стартовой линии к центру (мм):"
                    : "Startup line inward shift (mm):";
            }
        }

        // Returns the localized dynamic hint format string for the shift preview
        public static string SettingsShiftHintFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Крайние координаты -110 / +110 мм будут сдвинуты до -{0} / +{0} мм.\nНастройки сохраняются в реестре Windows для текущего пользователя."
                    : "Edge coordinates -110 / +110 mm will be shifted to -{0} / +{0} mm.\nSettings are saved in the Windows Registry for the current user.";
            }
        }

        // Returns the localized Save button text
        public static string BtnSave
        {
            get { return Program.IsRussian ? "Сохранить" : "Save"; }
        }

        // Returns the localized Cancel button text
        public static string BtnCancel
        {
            get { return Program.IsRussian ? "Отмена" : "Cancel"; }
        }

        // Returns the localized placeholder text inside the drag-and-drop area
        public static string DropZonePrompt
        {
            get
            {
                return Program.IsRussian
                    ? "Перетащите файл .gcode сюда\n(или нажмите, чтобы выбрать)\n\nКонвертация Flash Studio / Orca -> FlashPrint 5"
                    : "Drag & drop .gcode file here\n(or click to browse)\n\nConvert Flash Studio / Orca -> FlashPrint 5";
            }
        }

        // Returns the localized header shown above the selected filename
        public static string DropZoneSelectedPrefix
        {
            get { return Program.IsRussian ? "Выбран файл для конвертации:" : "Selected file for conversion:"; }
        }

        // Returns the localized Convert button text
        public static string BtnConvert
        {
            get { return Program.IsRussian ? "Конвертировать" : "Convert"; }
        }

        // Returns the localized title for the OpenFileDialog
        public static string OpenDialogTitle
        {
            get { return Program.IsRussian ? "Выберите файл G-кода" : "Select a G-Code file"; }
        }

        // Returns the localized file filter for the OpenFileDialog
        public static string OpenDialogFilter
        {
            get
            {
                return Program.IsRussian
                    ? "Файлы G-кода (*.gcode)|*.gcode|Все файлы (*.*)|*.*"
                    : "G-Code files (*.gcode)|*.gcode|All files (*.*)|*.*";
            }
        }

        // Returns the localized MessageBox title for successful conversion
        public static string TitleDone
        {
            get { return Program.IsRussian ? "Flash Decompiler — Готово" : "Flash Decompiler — Done"; }
        }

        // Returns the localized MessageBox title when no changes were required
        public static string TitleNoChanges
        {
            get { return Program.IsRussian ? "Flash Decompiler — Без изменений" : "Flash Decompiler — No Changes"; }
        }

        // Returns the localized MessageBox title for errors
        public static string TitleError
        {
            get { return Program.IsRussian ? "Flash Decompiler — Ошибка" : "Flash Decompiler — Error"; }
        }

        // Returns the localized summary message format for successful conversion
        public static string MsgSuccessFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Конвертация успешно завершена.\n\nИсправлено строк стартовой линии: {0}\nСконвертировано строк экструзии (M83 -> M82): {1}\nВсего изменено строк: {2}\n\nТеперь файл можно открывать и печатать в FlashPrint 5."
                    : "Conversion completed successfully.\n\nStartup purge lines fixed: {0}\nExtrusion lines converted (M83 -> M82): {1}\nTotal modified lines: {2}\n\nYou can now open and print the file in FlashPrint 5.";
            }
        }

        // Returns the localized message when the file is already compatible
        public static string MsgNoChanges
        {
            get
            {
                return Program.IsRussian
                    ? "Файл уже совместим с FlashPrint 5 (нарушений границ и относительной экструзии M83 не найдено). Файл не изменялся."
                    : "The file is already compatible with FlashPrint 5 (no boundary issues or M83 relative extrusion found). The file was not modified.";
            }
        }

        // Returns the localized error message for non-.gcode files
        public static string MsgInvalidFile
        {
            get
            {
                return Program.IsRussian
                    ? "Неверный тип файла. Выберите или перетащите файл с расширением .gcode."
                    : "Invalid file type. Please select or drag a file with the .gcode extension.";
            }
        }

        // Returns the localized error message format for file I/O access failures
        public static string MsgAccessErrorFormat
        {
            get
            {
                return Program.IsRussian
                    ? "Не удалось обработать файл {0}. Проверьте, не открыт ли он в другой программе."
                    : "Failed to process file {0}. Please check if it is open in another program.";
            }
        }

        // Embedded Russian HTML documentation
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
<h1>Flash Decompiler — Конвертер G-кода (v1.5)</h1>
<p>Утилита преобразует файлы <code>.gcode</code>, экспортированные из <b>Flash Studio Desktop (Orca-FlashForge)</b> и других современных слайсеров, в формат, полностью совместимый с программой <b>FlashPrint 5</b>.</p>

<h2>Совместимые принтеры</h2>
<p>Разработано для <b>FlashForge Adventurer 5M</b> (рабочая область 220&times;220 мм, координаты от -110 до +110 мм). Также подходит для других принтеров FlashForge с аналогичным размером стола (например, Adventurer 5M Pro).</p>

<h2>Что именно исправляет программа</h2>
<ul>
  <li><b>1. Ошибка выхода за пределы стола (Purge Line):</b><br>
  Flash Studio Desktop строит стартовую линию прочистки сопла по самому краю стола (координаты <code>110</code>, <code>-110</code>, <code>-109.6</code>), из-за чего FlashPrint 5 может блокировать отправку на печать. Программа находит такие координаты <b>только в стартовом блоке</b> (до начала печати модели) и сдвигает их к центру на заданное в меню <b>Настройки</b> расстояние (по умолчанию 10 мм &rarr; до <code>&plusmn;100 мм</code>), не затрагивая геометрию самой детали.</li>

  <li><b>2. Пропажа линий и неверный расход пластика (конвертация M83 &rarr; M82):</b><br>
  Современные слайсеры используют относительную экструзию (<code>M83</code>), где каждое значение <code>E</code> означает приращение пластика на текущем шаге. Просмотрщик FlashPrint 5 игнорирует <code>M83</code> и читает все <code>E</code> как абсолютные (<code>M82</code>). Flash Decompiler заменяет <code>M83</code> на <code>M82</code> и точно пересчитывает все значения <code>E</code> в абсолютные координаты (с учётом всех сбросов <code>G92 E0</code>).</li>

  <li><b>3. Нормализация дробных чисел:</b><br>
  Короткая запись чисел без нуля (например, <code>E.8</code>, <code>Z.2</code>, <code>X-.439</code>) приводится к строгому виду (<code>E0.8</code>, <code>Z0.2</code>, <code>X-0.439</code>).</li>
</ul>

<h2>Настройки и выбор языка</h2>
<ul>
  <li><b>Language:</b> позволяет вручную переключить язык интерфейса (English / Русский), если системная локаль определилась некорректно. Выбор сохраняется автоматически.</li>
  <li><b>Настройки &rarr; Сдвигать координаты за пределами стола:</b> включает или отключает смещение стартовой линии. Если функция не нужна, снимите галочку.</li>
  <li><b>Настройки &rarr; Сдвиг стартовой линии к центру (мм):</b> задаёт глубину смещения (от 0 до 30 мм, по умолчанию 10 мм). Повторный запуск на уже обработанном файле дополнительно подожмёт линию, если новый сдвиг больше предыдущего.</li>
</ul>

<div class='box'>
  <b>Безопасность данных:</b> Комментарии, блок настроек (<code>CONFIG_BLOCK</code>), миниатюры (<code>THUMBNAIL_BLOCK</code>), кодировка UTF-8 и переносы строк сохраняются без изменений. Перезапись выполняется атомарно через временный файл. Все настройки хранятся в реестре Windows для текущего пользователя.
</div>

<h2>Как пользоваться</h2>
<ul>
  <li><b>Способ 1 (окно программы):</b> перетащите файл <code>.gcode</code> в верхнее поле (или кликните по нему для выбора) и нажмите кнопку <b>Конвертировать</b>.</li>
  <li><b>Способ 2 (быстрый):</b> перетащите файл <code>.gcode</code> мышкой прямо на значок <code>FlashDecompiler.exe</code>. Программа сразу выполнит конвертацию без открытия главного окна, подаст системный звук, покажет отчёт и закроется после нажатия <b>OK</b>.</li>
</ul>
</body></html>";

        // Embedded English HTML documentation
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
<h1>Flash Decompiler — G-Code Converter (v1.5)</h1>
<p>This utility converts <code>.gcode</code> files exported from <b>Flash Studio Desktop (Orca-FlashForge)</b> and other modern slicers into a format fully compatible with <b>FlashPrint 5</b>.</p>

<h2>Supported Printers</h2>
<p>Designed for <b>FlashForge Adventurer 5M</b> (220&times;220 mm build plate, coordinates from -110 to +110 mm). Compatible with other FlashForge printers sharing the same build plate size (e.g., Adventurer 5M Pro).</p>

<h2>What This Tool Fixes</h2>
<ul>
  <li><b>1. Out-of-Bounds Purge Line Error:</b><br>
  Flash Studio Desktop places the startup purge line at the very edge of the bed (<code>110</code>, <code>-110</code>, <code>-109.6</code>), which can cause FlashPrint 5 to reject the file. This tool scans <b>only the startup block</b> (before model printing begins) and shifts out-of-bounds X/Y coordinates inward by the distance configured in <b>Settings</b> (default 10 mm &rarr; <code>&plusmn;100 mm</code>), leaving model geometry untouched.</li>

  <li><b>2. Missing Preview Lines &amp; Wrong Filament Usage (M83 &rarr; M82 Conversion):</b><br>
  Modern slicers output relative extrusion (<code>M83</code>), where each <code>E</code> value represents an incremental step. FlashPrint 5 ignores <code>M83</code> and reads all <code>E</code> values as absolute (<code>M82</code>). Flash Decompiler replaces <code>M83</code> with <code>M82</code> and recalculates all <code>E</code> values into exact absolute coordinates (respecting all <code>G92 E0</code> resets).</li>

  <li><b>3. Decimal Number Normalization:</b><br>
  Shorthand decimals without leading zeros (e.g., <code>E.8</code>, <code>Z.2</code>, <code>X-.439</code>) are normalized to strict format (<code>E0.8</code>, <code>Z0.2</code>, <code>X-0.439</code>).</li>
</ul>

<h2>Settings &amp; Language</h2>
<ul>
  <li><b>Language:</b> lets you manually switch the UI language (English / Русский) at any time. Your selection is saved automatically.</li>
  <li><b>Settings &rarr; Shift out-of-bounds coordinates inward:</b> toggles startup purge line shifting on or off. Uncheck if you do not need this adjustment.</li>
  <li><b>Settings &rarr; Startup line inward shift (mm):</b> sets the inward shift distance (0 to 30 mm, default 10 mm). Re-running on an already converted file will shift the line further inward if the new offset is larger.</li>
</ul>

<div class='box'>
  <b>Data Safety:</b> Comments, configuration blocks (<code>CONFIG_BLOCK</code>), thumbnails (<code>THUMBNAIL_BLOCK</code>), UTF-8 encoding, and original line endings are preserved verbatim. File replacement is performed atomically via a temporary file. All settings are stored in the Windows Registry for the current user.
</div>

<h2>How to Use</h2>
<ul>
  <li><b>Method 1 (GUI):</b> Drag and drop a <code>.gcode</code> file into the drop zone (or click it to browse) and press <b>Convert</b>.</li>
  <li><b>Method 2 (Quick Drag &amp; Drop):</b> Drag a <code>.gcode</code> file directly onto <code>FlashDecompiler.exe</code>. It converts immediately without opening the main window, plays a system sound, displays the summary, and closes automatically when you click <b>OK</b>.</li>
</ul>
</body></html>";
    }
}
