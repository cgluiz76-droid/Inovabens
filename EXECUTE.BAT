@echo off
:: Duplo clique: roda o Inovabens no computador (Docker + banco + dotnet run) e abre o navegador.
:: O passo a passo está em rodar-local.ps1, na mesma pasta.
start "Inovabens" powershell -NoExit -ExecutionPolicy Bypass -File "%~dp0rodar-local.ps1"
