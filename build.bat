@echo off
setlocal

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] Built-in .NET Framework 64-bit compiler not found: %CSC%
  exit /b 1
)

if not exist "Microsoft.Web.WebView2.Core.dll" (
  echo [ERROR] Missing Microsoft.Web.WebView2.Core.dll next to build.bat.
  echo Copy Microsoft.Web.WebView2.Core.dll, Microsoft.Web.WebView2.WinForms.dll,
  echo and WebView2Loader.dll from the Microsoft.Web.WebView2 NuGet package.
  exit /b 1
)

echo Building CLEARDRIVE (x64)...
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ ^
  /win32icon:"ui\cleardrive.ico" ^
  /out:"ClearDrive.exe" ^
  /r:System.Windows.Forms.dll ^
  /r:System.Drawing.dll ^
  /r:System.Web.Extensions.dll ^
  /r:"Microsoft.Web.WebView2.Core.dll" ^
  /r:"Microsoft.Web.WebView2.WinForms.dll" ^
  "src\ClearDriveApp.cs" "src\ClearDriveEngine.cs"

if errorlevel 1 (
  echo [FAILED] Build failed.
  exit /b 1
)

echo [OK] Built ClearDrive.exe successfully!
exit /b 0
