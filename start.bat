@echo off
chcp 65001 >nul
title PhoneLink
cd /d "%~dp0"
node server.js
pause
