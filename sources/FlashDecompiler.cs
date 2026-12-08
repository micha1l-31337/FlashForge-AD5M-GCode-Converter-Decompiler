/*
 * ============================================================================
 * Flash Decompiler — G-Code Converter (Flash Studio Desktop -> FlashPrint 5) v1.3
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
 *   1. Startup Purge Line Boundary Fix:
 *      Isolates ONLY the startup G-code block (skipping CONFIG_BLOCK and
 *      THUMBNAIL_BLOCK, stopping at ;LAYER_CHANGE or ; filament start gcode).
 *      Shifts G0/G1 X/Y coordinates outside the safe zone (-108..+108 mm)
 *      inward by 5.0 mm (clamped to +/-105.0 mm) while preserving pass spacing.
 *   2. Relative to Absolute Extrusion Conversion (M83 -> M82):
 *      FlashPrint 5 ignores M83 (relative extrusion) and interprets E values
 *      as absolute, causing missing lines, distorted preview, and wrong
 *      filament estimates. This tool replaces M83 with M82 and recalculates
 *      all E values across the executable G-code using high-precision decimal
 *      arithmetic, properly handling G92 E resets.
 *   3. Number Normalization:
 *      Adds leading zeros to shorthand decimals (e.g., .8 -> 0.8, -.8 -> -0.8)
 *      in G0-G3 movement commands for maximum compatibility with FlashPrint 5.
 *   4. Data Safety:
 *      Preserves UTF-8 encoding, original line endings (LF/CRLF), comments,
 *      configuration blocks, and thumbnails. Uses atomic file replacement.
 *
 * USAGE:
 *   - Quick Mode: Drag and drop a .gcode file directly onto FlashDecompiler.exe.
 *   - GUI Mode: Double-click FlashDecompiler.exe, drop a .gcode file into the
 *     drop zone (or click to browse), and press Convert.
 *
 * COMPATIBILITY:
 *   Built for Windows 10 / 11 using standard .NET Framework 4.x (C# 5 / csc.exe).
 *   Zero external dependencies. Automatically detects system language (RU / EN).
 * ============================================================================
 */

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace FlashDecompiler
{
    internal struct ConversionStats
    {
        public int PurgeLinesFixed;
        public int ExtrusionLinesConverted;
        public int M83ReplacedCount;
        public int TotalModifiedLines;
    }

    static class Program
    {
        // Purge line boundary settings
        private const decimal SafeLimit = 108.0m;             // Safe bed boundary (-108..108 mm)
        private const decimal ShiftAmount = 5.0m;             // Inward shift distance (mm)
        private const decimal MaxAllowed = 105.0m;            // Hard clamp after shift (mm)
        private static readonly bool OverwriteOriginal = true; // true = atomic overwrite, false = save as _fixed

        // System UI language detection (Russian if OS is Russian, English for all other locales)
        public static readonly bool IsRussian =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

        // Compiled regular expressions
        private static readonly Regex M83Regex = new Regex(@"^(\s*)M83(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex M82Regex = new Regex(@"^\s*M82(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G92Regex = new Regex(@"^\s*G92(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex G01Regex = new Regex(@"^\s*G[01](?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GMoveAnyRegex = new Regex(@"^\s*G[0-3](?=\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex XYCoordRegex = new Regex(@"(?<![A-Za-z])([XY])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EParamRegex = new Regex(@"(?<![A-Za-z])([E])([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LeadingDotRegex = new Regex(@"(?<![A-Za-z])([XYZIJRF])([+-]?)(\.\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // If launched with a file argument (Drag-and-Drop onto EXE/shortcut), run headless and show MessageBox
            if (args != null && args.Length > 0)
            {
                RunSingleFileWithMessageBox(args[0]);
                return;
            }

            // If launched by double-click without arguments, open the GUI window
            Application.Run(new MainForm());
        }

        public static void RunSingleFileWithMessageBox(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) ||
                !File.Exists(filePath) ||
                !string.Equals(Path.GetExtension(filePath), ".gcode", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    Strings.MsgInvalidFile,
                    Strings.TitleError,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            try
            {
                ConversionStats stats = ProcessGCodeFile(filePath);

                if (stats.TotalModifiedLines > 0)
                {
                    MessageBox.Show(
                        string.Format(Strings.MsgSuccessFormat, stats.PurgeLinesFixed, stats.ExtrusionLinesConverted, stats.TotalModifiedLines),
                        Strings.TitleDone,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(
                        Strings.MsgNoChanges,
                        Strings.TitleNoChanges,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
            }
            catch (Exception)
            {
                MessageBox.Show(
                    string.Format(Strings.MsgAccessErrorFormat, Path.GetFileName(filePath)),
                    Strings.TitleError,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        public static ConversionStats ProcessGCodeFile(string filePath)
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

        private static bool TryConvertLine(
            string line,
            bool inStartupBlock,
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

            // 4a. Startup Purge Line X/Y boundary fix (ONLY in startup block, ONLY G0/G1)
            if (inStartupBlock && G01Regex.IsMatch(codePart))
            {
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

                    if (Math.Abs(val) > SafeLimit)
                    {
                        decimal newVal;
                        if (val > 0m)
                        {
                            newVal = val - ShiftAmount;
                            if (newVal > MaxAllowed) newVal = MaxAllowed;
                        }
                        else
                        {
                            newVal = val + ShiftAmount;
                            if (newVal < -MaxAllowed) newVal = -MaxAllowed;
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
    // Main GUI Window (Drop Zone + Convert Button + Help (?) Menu)
    // ========================================================================
    internal class MainForm : Form
    {
        private Panel dropPanel;
        private Label dropLabel;
        private Button convertButton;
        private string selectedFilePath;
        private bool isDragHover;

        public MainForm()
        {
            InitializeUI();
            TryApplySystemPrinterIcon();
        }

        private void InitializeUI()
        {
            this.Text = Strings.AppTitle;
            this.ClientSize = new Size(480, 320);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            this.BackColor = Color.FromArgb(245, 246, 248);

            // Top MenuStrip with "Help (?)"
            MenuStrip menuStrip = new MenuStrip();
            menuStrip.BackColor = Color.White;
            ToolStripMenuItem helpMenuItem = new ToolStripMenuItem("Help (?)");
            helpMenuItem.Click += delegate(object sender, EventArgs e)
            {
                using (HelpForm helpForm = new HelpForm(this.Icon))
                {
                    helpForm.ShowDialog(this);
                }
            };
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
            dropLabel.Text = Strings.DropZonePrompt;
            dropLabel.Padding = new Padding(16);
            dropLabel.Click += DropPanel_Click;

            dropPanel.Controls.Add(dropLabel);
            this.Controls.Add(dropPanel);

            // Large Convert Button (same width as drop zone, directly underneath)
            convertButton = new Button();
            convertButton.Location = new Point(20, 238);
            convertButton.Size = new Size(440, 58);
            convertButton.Text = Strings.BtnConvert;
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
                ofd.Filter = "G-Code files (*.gcode)|*.gcode|All files (*.*)|*.*";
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

            Program.RunSingleFileWithMessageBox(selectedFilePath);
        }
    }

    // ========================================================================
    // Embedded Bilingual Help Window (Styled HTML Viewer)
    // ========================================================================
    internal class HelpForm : Form
    {
        private WebBrowser browser;
        private Button langToggleButton;
        private bool showRussian;

        public HelpForm(Icon parentIcon)
        {
            showRussian = Program.IsRussian;
            this.Text = Strings.HelpWindowTitle;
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

            Button closeButton = new Button();
            closeButton.Text = "OK";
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
            langToggleButton.Text = showRussian ? "Switch to English" : "На русском";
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
    // Bilingual Localization Strings (Auto-selected by OS UI Language)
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
                    ? "Конвертация успешно завершена.\n\nИсправлено строк стартовой линии: {0}\nСконвертировано строк экструзии (M83 -> M82): {1}\nВсего изменено строк: {2}\n\nТеперь файл можно открывать и печатать в FlashPrint 5."
                    : "Conversion completed successfully.\n\nStartup purge lines fixed: {0}\nExtrusion lines converted (M83 -> M82): {1}\nTotal modified lines: {2}\n\nYou can now open and print the file in FlashPrint 5.";
            }
        }

        public static string MsgNoChanges
        {
            get
            {
                return Program.IsRussian
                    ? "Файл уже совместим с FlashPrint 5 (нарушений границ и относительной экструзии M83 не найдено). Файл не изменялся."
                    : "The file is already compatible with FlashPrint 5 (no boundary issues or M83 relative extrusion found). The file was not modified.";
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

        public static string HelpWindowTitle
        {
            get { return Program.IsRussian ? "Справка — Flash Decompiler" : "Help — Flash Decompiler"; }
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
<h1>Flash Decompiler — Конвертер G-кода (v1.3)</h1>
<p>Утилита преобразует файлы <code>.gcode</code>, экспортированные из <b>Flash Studio Desktop (Orca-FlashForge)</b> и других современных слайсеров, в формат, полностью совместимый с программой <b>FlashPrint 5</b>.</p>

<h2>Совместимые принтеры</h2>
<p>Разработано для <b>FlashForge Adventurer 5M</b> (рабочая область 220&times;220 мм, координаты от -110 до +110 мм). Также подходит для других принтеров FlashForge с аналогичным размером стола (например, Adventurer 5M Pro).</p>

<h2>Зачем нужна конвертация и что именно исправляется</h2>
<ul>
  <li><b>1. Ошибка выхода за пределы стола (Purge Line):</b><br>
  Flash Studio Desktop строит стартовую линию прочистки сопла по самому краю стола (координаты <code>110</code>, <code>-110</code>, <code>-109.6</code>), из-за чего FlashPrint 5 блокирует отправку на печать. Программа находит такие координаты <b>только в стартовом блоке</b> (до начала печати модели) и аккуратно сдвигает их к центру на 5 мм (в безопасную зону <code>&plusmn;105 мм</code>), сохраняя расстояние между проходами.</li>

  <li><b>2. Пропажа линий и неверный расход пластика (конвертация M83 &rarr; M82):</b><br>
  Современные слайсеры используют относительную экструзию (<code>M83</code>), где каждое значение <code>E</code> означает приращение пластика на текущем шаге. Просмотрщик FlashPrint 5 игнорирует <code>M83</code> и читает все <code>E</code> как абсолютные (<code>M82</code>). Из-за этого половина линий модели и цифр на калибровочных тестах исчезает на предпросмотре, а расход показывается как 0.01 г.<br>
  <b>Как решается:</b> Flash Decompiler заменяет <code>M83</code> на <code>M82</code> и точно пересчитывает все значения <code>E</code> по всему файлу в абсолютные координаты (с учётом всех сбросов <code>G92 E0</code>). Используется точная десятичная арифметика без накопления погрешности. Прошивка принтера полностью поддерживает режим <code>M82</code>, поэтому физическая печать остаётся идентичной на 100%.</li>

  <li><b>3. Нормализация дробных чисел:</b><br>
  Короткая запись чисел без нуля (например, <code>E.8</code>, <code>Z.2</code>, <code>X-.439</code>) автоматически приводится к строгому виду (<code>E0.8</code>, <code>Z0.2</code>, <code>X-0.439</code>), чтобы исключить ошибки парсера FlashPrint 5.</li>
</ul>

<div class='box'>
  <b>Безопасность данных:</b> Комментарии, блок настроек (<code>CONFIG_BLOCK</code>), миниатюры (<code>THUMBNAIL_BLOCK</code>), кодировка UTF-8 и переносы строк сохраняются без изменений. Перезапись файла выполняется атомарно через временный файл.
</div>

<h2>Как пользоваться</h2>
<ul>
  <li><b>Способ 1 (окно программы):</b> перетащите файл <code>.gcode</code> в верхнее поле (или кликните по нему для выбора) и нажмите кнопку <b>Конвертировать</b>.</li>
  <li><b>Способ 2 (быстрый):</b> перетащите файл <code>.gcode</code> мышкой прямо на значок <code>FlashDecompiler.exe</code> на рабочем столе.</li>
</ul>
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
<h1>Flash Decompiler — G-Code Converter (v1.3)</h1>
<p>This utility converts <code>.gcode</code> files exported from <b>Flash Studio Desktop (Orca-FlashForge)</b> and other modern slicers into a format fully compatible with <b>FlashPrint 5</b>.</p>

<h2>Supported Printers</h2>
<p>Designed for <b>FlashForge Adventurer 5M</b> (220&times;220 mm build plate, coordinates from -110 to +110 mm). Compatible with other FlashForge printers sharing the same build plate size (e.g., Adventurer 5M Pro).</p>

<h2>Why Conversion Is Needed &amp; What It Fixes</h2>
<ul>
  <li><b>1. Out-of-Bounds Purge Line Error:</b><br>
  Flash Studio Desktop places the startup purge line at the very edge of the bed (<code>110</code>, <code>-110</code>, <code>-109.6</code>), causing FlashPrint 5 to reject the file. This tool scans <b>only the startup block</b> (before model printing begins) and shifts out-of-bounds X/Y coordinates inward by 5 mm (clamped to <code>&plusmn;105 mm</code>), preserving pass spacing.</li>

  <li><b>2. Missing Preview Lines &amp; Wrong Filament Usage (M83 &rarr; M82 Conversion):</b><br>
  Modern slicers output relative extrusion (<code>M83</code>), where each <code>E</code> value represents an incremental step. FlashPrint 5 ignores <code>M83</code> and reads all <code>E</code> values as absolute (<code>M82</code>), causing parts of the model or calibration patterns to vanish in preview and showing ~0.01 g filament usage.<br>
  <b>How it works:</b> Flash Decompiler replaces <code>M83</code> with <code>M82</code> and recalculates all <code>E</code> values across the entire file into exact absolute coordinates (respecting all <code>G92 E0</code> resets) using high-precision decimal math with zero drift. Printer firmware natively supports <code>M82</code>, so the physical print remains 100% identical.</li>

  <li><b>3. Decimal Number Normalization:</b><br>
  Shorthand decimals without leading zeros (e.g., <code>E.8</code>, <code>Z.2</code>, <code>X-.439</code>) are normalized to strict format (<code>E0.8</code>, <code>Z0.2</code>, <code>X-0.439</code>) for full compatibility with FlashPrint 5.</li>
</ul>

<div class='box'>
  <b>Data Safety:</b> Comments, configuration blocks (<code>CONFIG_BLOCK</code>), thumbnails (<code>THUMBNAIL_BLOCK</code>), UTF-8 encoding, and original line endings are preserved verbatim. File replacement is performed atomically via a temporary file.
</div>

<h2>How to Use</h2>
<ul>
  <li><b>Method 1 (GUI):</b> Drag and drop a <code>.gcode</code> file into the drop zone (or click it to browse) and press <b>Convert</b>.</li>
  <li><b>Method 2 (Quick Drag &amp; Drop):</b> Drag a <code>.gcode</code> file directly onto the <code>FlashDecompiler.exe</code> icon or shortcut on your desktop.</li>
</ul>
</body></html>";
    }
}
