@echo off
REM Build script for FlashDecompiler.exe v1.6
chcp 65001 >nul
pushd "%~dp0"

set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist %CSC% set CSC="C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"

set ICON_ARG=
set TEMP_ICON=0

if exist "icon.ico" (
    echo Found custom icon.ico, using it...
    set ICON_ARG=/win32icon:icon.ico
) else (
    echo Custom icon.ico not found. Extracting Windows Printer icon...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Add-Type -AssemblyName System.Drawing; $sig = '[DllImport(\"shell32.dll\", CharSet=CharSet.Unicode)] public static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);'; $win32 = Add-Type -MemberDefinition $sig -Name NativeIcon -Namespace Win32 -PassThru; $dll = Join-Path $env:SystemRoot 'System32\shell32.dll'; $h = $win32::ExtractIcon([IntPtr]::Zero, $dll, 16); if ($h.ToInt64() -gt 1) { $ico = [System.Drawing.Icon]::FromHandle($h); $fs = [System.IO.File]::Create('printer.ico'); $ico.Save($fs); $fs.Close(); $ico.Dispose(); }"
    if exist "printer.ico" (
        set ICON_ARG=/win32icon:printer.ico
        set TEMP_ICON=1
    ) else (
        echo Warning: Could not extract system icon. Compiling without icon...
    )
)

echo Compiling FlashDecompiler.cs...
%CSC% /nologo /target:winexe /optimize+ /codepage:65001 %ICON_ARG% /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:FlashDecompiler.exe FlashDecompiler.cs
set BUILD_ERR=%errorlevel%

if "%TEMP_ICON%"=="1" (
    if exist "printer.ico" del "printer.ico"
)

if %BUILD_ERR% equ 0 (
    echo Done! FlashDecompiler.exe created successfully.
) else (
    echo Compilation failed with error code %BUILD_ERR%.
)

popd
pause
