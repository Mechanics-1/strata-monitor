@echo off
rem Сборка Strata Monitor встроенным компилятором .NET Framework (без установки SDK)
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo Компилятор csc.exe не найден.
  exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:app.ico /out:strata_monitor.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll ^
  /r:System.Windows.Forms.dll /r:System.Runtime.Serialization.dll ^
  Monitor.cs
if errorlevel 1 (
  echo Ошибка сборки.
  exit /b 1
)
echo Готово: strata_monitor.exe
endlocal
