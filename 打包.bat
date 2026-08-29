@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo === 安装依赖并打包 GLM-TrayBadge ===
python -m pip install pillow pyinstaller --quiet --disable-pip-version-check
python make_icon.py
python -m PyInstaller --onefile --noconsole --name GLM-TrayBadge --icon icon.ico --clean --noconfirm glm_tray.py
echo.
echo 完成！产物: dist\GLM-TrayBadge.exe
pause
