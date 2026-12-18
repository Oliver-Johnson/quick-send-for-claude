@echo off
setlocal
rem Builds ClaudeQuickSend.exe using the C# compiler that ships inside Windows.

set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FW%\csc.exe" (
    echo Couldn't find the .NET Framework C# compiler in %WINDIR%\Microsoft.NET.
    if /i not "%~1"=="nopause" pause
    exit /b 1
)
set "WPF=%FW%\WPF"

pushd "%~dp0"
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:ClaudeQuickSend.exe /win32manifest:app.manifest ^
  /reference:"%WPF%\PresentationCore.dll" /reference:"%WPF%\PresentationFramework.dll" /reference:"%WPF%\WindowsBase.dll" ^
  /reference:"%FW%\System.Xaml.dll" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ^
  ClaudeQuickSend.cs Core.cs Replies.cs History.cs ReplyViews.cs Maths.cs MathsWpf.cs
if errorlevel 1 (
    echo.
    echo Build failed - copy the errors above and send them to Claude.
    popd
    if /i not "%~1"=="nopause" pause
    exit /b 1
)
echo.
echo Built ClaudeQuickSend.exe
popd
if /i not "%~1"=="nopause" pause
