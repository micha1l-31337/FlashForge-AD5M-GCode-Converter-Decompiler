@echo off
REM Build script for FlashDecompiler.exe v1.7
REM Automatically packs icon.ico / icon.png (256x256) into a multi-size ICO
REM (16, 24, 32, 48, 64, 256 px with full alpha) and refreshes Windows icon cache.
chcp 65001 >nul
pushd "%~dp0"

set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist %CSC% set CSC="C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"

set ICON_ARG=
set TEMP_ICON=0
set SRC_ICON=

if exist "icon.ico" set SRC_ICON=icon.ico
if "%SRC_ICON%"=="" if exist "icon.png" set SRC_ICON=icon.png

if not "%SRC_ICON%"=="" (
    echo Found custom %SRC_ICON%. Building multi-size ICO ^(16, 24, 32, 48, 64, 256 px^)...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$cs = 'using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.IO; public static class MultiIcoBuilder {   private static Bitmap LoadBestBitmap(string path) {     byte[] data = File.ReadAllBytes(path);     if (data.Length > 22 && data[0] == 0 && data[1] == 0 && data[2] == 1 && data[3] == 0) {       int count = BitConverter.ToUInt16(data, 4);       int bestW = -1, bestOff = 0, bestLen = 0;       for (int i = 0; i < count; i++) {         int e = 6 + i * 16; if (e + 16 > data.Length) break;         int w = data[e] == 0 ? 256 : data[e];         int len = BitConverter.ToInt32(data, e + 8);         int off = BitConverter.ToInt32(data, e + 12);         if (w > bestW && off > 0 && off + len <= data.Length) { bestW = w; bestOff = off; bestLen = len; }       }       if (bestLen > 8 && data[bestOff] == 0x89 && data[bestOff+1] == 0x50 && data[bestOff+2] == 0x4E && data[bestOff+3] == 0x47) {         using (MemoryStream ms = new MemoryStream(data, bestOff, bestLen)) return new Bitmap(ms);       }       using (Icon ic = new Icon(path, 256, 256)) return ic.ToBitmap();     }     return new Bitmap(path);   }   private static byte[] EncodeDib32(Bitmap bmp) {     int w = bmp.Width, h = bmp.Height;     int xorStride = w * 4;     int andStride = ((w + 31) / 32) * 4;     using (MemoryStream ms = new MemoryStream()) using (BinaryWriter bw = new BinaryWriter(ms)) {       bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32);       bw.Write(0); bw.Write(xorStride * h + andStride * h); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);       for (int y = h - 1; y >= 0; y--) {         for (int x = 0; x < w; x++) {           Color c = bmp.GetPixel(x, y);           bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);         }       }       byte[] andMask = new byte[andStride * h];       for (int y = 0; y < h; y++) {         for (int x = 0; x < w; x++) {           if (bmp.GetPixel(x, h - 1 - y).A < 128) andMask[y * andStride + (x >> 3)] |= (byte)(0x80 >> (x & 7));         }       }       bw.Write(andMask);       return ms.ToArray();     }   }   public static void Build(string srcPath, string dstPath) {     int[] sizes = new int[] { 16, 24, 32, 48, 64, 256 };     List<byte[]> frames = new List<byte[]>();     using (Bitmap src = LoadBestBitmap(srcPath)) {       foreach (int sz in sizes) {         using (Bitmap resized = new Bitmap(sz, sz, PixelFormat.Format32bppArgb)) {           using (Graphics g = Graphics.FromImage(resized)) {             g.Clear(Color.Transparent);             g.InterpolationMode = InterpolationMode.HighQualityBicubic;             g.SmoothingMode = SmoothingMode.HighQuality;             g.PixelOffsetMode = PixelOffsetMode.HighQuality;             g.CompositingQuality = CompositingQuality.HighQuality;             g.DrawImage(src, 0, 0, sz, sz);           }           if (sz >= 256) {             using (MemoryStream ms = new MemoryStream()) { resized.Save(ms, ImageFormat.Png); frames.Add(ms.ToArray()); }           } else {             frames.Add(EncodeDib32(resized));           }         }       }     }     using (FileStream fs = File.Create(dstPath)) using (BinaryWriter bw = new BinaryWriter(fs)) {       bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);       int offset = 6 + sizes.Length * 16;       for (int i = 0; i < sizes.Length; i++) {         byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);         bw.Write(dim); bw.Write(dim); bw.Write((byte)0); bw.Write((byte)0);         bw.Write((short)1); bw.Write((short)32);         bw.Write(frames[i].Length); bw.Write(offset);         offset += frames[i].Length;       }       foreach (byte[] f in frames) bw.Write(f);     }   } }'; Add-Type -TypeDefinition $cs -ReferencedAssemblies System.Drawing; [MultiIcoBuilder]::Build('%SRC_ICON%', '_multi_icon.ico');"
    if exist "_multi_icon.ico" (
        set ICON_ARG=/win32icon:_multi_icon.ico
        set TEMP_ICON=1
    ) else (
        echo Warning: Multi-size conversion failed, using original %SRC_ICON%...
        set ICON_ARG=/win32icon:%SRC_ICON%
    )
) else (
    echo Custom icon.ico not found. Extracting Windows Printer icon...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Add-Type -AssemblyName System.Drawing; $sig = '[DllImport(\"shell32.dll\", CharSet=CharSet.Unicode)] public static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);'; $win32 = Add-Type -MemberDefinition $sig -Name NativeIcon -Namespace Win32 -PassThru; $dll = Join-Path $env:SystemRoot 'System32\shell32.dll'; $h = $win32::ExtractIcon([IntPtr]::Zero, $dll, 16); if ($h.ToInt64() -gt 1) { $ico = [System.Drawing.Icon]::FromHandle($h); $fs = [System.IO.File]::Create('_multi_icon.ico'); $ico.Save($fs); $fs.Close(); $ico.Dispose(); }"
    if exist "_multi_icon.ico" (
        set ICON_ARG=/win32icon:_multi_icon.ico
        set TEMP_ICON=1
    ) else (
        echo Warning: Could not extract system icon. Compiling without icon...
    )
)

echo Compiling FlashDecompiler.cs...
%CSC% /nologo /target:winexe /optimize+ /codepage:65001 %ICON_ARG% /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:FlashDecompiler.exe FlashDecompiler.cs
set BUILD_ERR=%errorlevel%

if "%TEMP_ICON%"=="1" (
    if exist "_multi_icon.ico" del "_multi_icon.ico"
)

if %BUILD_ERR% equ 0 (
    echo Done! FlashDecompiler.exe created successfully.
    echo Refreshing Windows Explorer icon cache...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$s='[DllImport(\"shell32.dll\")] public static extern void SHChangeNotify(int e, int f, IntPtr i1, IntPtr i2);'; $t=Add-Type -MemberDefinition $s -Name ShNotify -Namespace Win32 -PassThru; $t::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero);"
    if exist "%SystemRoot%\System32\ie4uinit.exe" "%SystemRoot%\System32\ie4uinit.exe" -show >nul 2>&1
) else (
    echo Compilation failed with error code %BUILD_ERR%.
)

popd
pause
