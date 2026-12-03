@echo off
chcp 65001 >nul
title Quest 3 - 120 Hz Activator
echo Ожидание подключения шлема Quest 3 по USB (должна быть включена отладка по USB)...
"%~dp0adb\adb.exe" wait-for-device
"%~dp0adb\adb.exe" shell settings put global low_power 0
"%~dp0adb\adb.exe" shell setprop debug.oculus.refreshRate 120
for /f %%i in ('"%~dp0adb\adb.exe" shell getprop debug.oculus.refreshRate') do set HZ=%%i
echo Готово! Частота обновления Quest 3 выставлена на: %HZ% Гц. Кабель можно отключать.
pause
