@echo off
setlocal EnableExtensions
cd /d "%~dp0"
title Publish Spotify Launcher to GitHub

where git >nul 2>nul
if errorlevel 1 goto :needgit
where gh >nul 2>nul
if errorlevel 1 goto :needgh

gh auth status >nul 2>nul
if errorlevel 1 (
  echo Signing in to GitHub. Follow the prompts and your browser will open.
  gh auth login --hostname github.com --git-protocol https --web
  if errorlevel 1 goto :fail
)
gh auth setup-git

if not exist ".git" (
  git init -b main
  if errorlevel 1 goto :fail
)

rem commits need a name and email; use your GitHub account if none is set
git config user.name >nul 2>nul
if errorlevel 1 for /f "usebackq delims=" %%A in (`gh api user --jq ".login"`) do git config user.name "%%A"
git config user.email >nul 2>nul
if errorlevel 1 for /f "usebackq delims=" %%A in (`gh api user --jq "(.id|tostring) + \"+\" + .login + \"@users.noreply.github.com\""`) do git config user.email "%%A"

git add -A
git diff --cached --quiet
if errorlevel 1 (
  git commit -m "Spotify Launcher 3.0"
  if errorlevel 1 goto :fail
)

git remote get-url origin >nul 2>nul
if not errorlevel 1 goto :push

set "VIS=--private"
echo.
echo The repository can be private (only you) or public (anyone can see and download it).
choice /c RU /m "Press R for private, U for public"
if errorlevel 2 set "VIS=--public"
gh repo create spotify-launcher %VIS% --source=. --remote=origin --description "Launch Spotify or Spicetify, repair it after updates, back it up"
if errorlevel 1 goto :fail

:push
git push -u origin main
if errorlevel 1 goto :fail
echo.
echo Done. Opening the repository...
gh repo view --web
pause
exit /b 0

:needgit
echo Git is not installed. Run this, then start this file again:
echo     winget install -e --id Git.Git
pause
exit /b 1

:needgh
echo The GitHub command line tool is not installed. Run this, then start this file again:
echo     winget install -e --id GitHub.cli
pause
exit /b 1

:fail
echo.
echo Something went wrong. Copy the messages above and send them to me.
pause
exit /b 1
