# MHGU Overlay

Large monster HP on top of **Monster Hunter Generations Ultimate** (Switch, v1.4.0) running on a PC emulator, plus Discord Rich Presence, in one small Windows app that lives in the tray.

*Português mais abaixo.*

## Features

- Large monster name, icon, HP bar, HP numbers and percentage, drawn over the game window only while a large monster is on screen.
- Adjust position and size in game with **Ctrl+Alt+I** (arrows move, Shift+arrows move fast, `+`/`-` resize, Enter saves, Esc undoes).
- **Discord Rich Presence**: "Hunting Rathalos · HP: 64% · Adept Gunlance". The hunting style is read from the game; pick your weapon in the tray menu. Can be turned off.
- Tray menu: adjust, Discord on/off, weapon, start with Windows, settings folder, uninstall, quit.
- English and Portuguese (follows the Windows language).
- Installs per user (no admin): Start menu shortcut and an entry in *Installed apps*. Or run it portable.

## Requirements

- Windows 10 or 11 (64-bit). Uses the .NET Framework that comes with Windows.
- MHGU **1.4.0** (title 0100770008DD8000) on **Eden**. It also looks for the game in Citron, Sudachi, suyu, yuzu and torzu (same family, same memory layout), but it was **only tested on Eden**. Ryujinx is not supported.

## Install

1. Download `MHGU-Overlay-v1.0.0.zip` from [Releases](../../releases) and extract it anywhere.
2. Run `MHGU-Overlay.exe`. It asks whether to install (Start menu + Installed apps) or just run.
3. Open the game. The overlay shows up when a large monster is on screen.

Windows SmartScreen may warn because the exe is not signed ("More info" → "Run anyway"). You can build it yourself from source instead (see below).

Settings are in `%APPDATA%\MHGU Overlay` (`overlay.ini`, `discord.ini`, `overlay.log`). Uninstall from *Installed apps* or from the tray menu; your settings are kept.

## How it works

The app does not modify the game or the emulator. It finds the emulator window whose title contains the game, and **reads** the emulator process memory (`ReadProcessMemory`) to find large monsters' HP. Discord is updated through Discord's local IPC pipe.

## Build from source

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

Output in `dist\`. No downloads, no NuGet: only the C# compiler shipped with Windows.

## Credits

- Monster ID → name table and the original idea of reading monster HP from the emulator: [MHGU-MHXX-HP-Overlay-For-Switch-Emulator](https://github.com/Alexander-Lancellott/MHGU-MHXX-HP-Overlay-For-Switch-Emulator) by Alexander-Lancellott (GPL-3.0).
- Monster part names: [Kiranico](https://mhgu.kiranico.com) (part code is included but turned off).
- Monster icons are taken from the game (© CAPCOM). Monster Hunter is a trademark of CAPCOM. This is an unofficial fan project, not affiliated with CAPCOM or Nintendo.

## License

GPL-3.0 (see `LICENSE`).

---

## Português

Vida dos monstros grandes por cima do **Monster Hunter Generations Ultimate** (versão 1.4.0) no emulador do PC, e o seu perfil do Discord mostrando o que você está caçando, num app pequeno que fica perto do relógio.

- Baixe o `MHGU-Overlay-v1.0.0.zip` em [Releases](../../releases), extraia e abra o `MHGU-Overlay.exe`. Ele pergunta se quer instalar (Menu Iniciar e Aplicativos instalados) ou só usar.
- No jogo, **Ctrl+Alt+I** ajusta lugar e tamanho (setas movem, Shift+setas rápido, `+`/`-` tamanho, Enter salva, Esc desfaz).
- No menu do ícone: Discord ligado/desligado, sua arma no Discord, abrir com o Windows, pasta de ajustes, desinstalar.
- Testado no **Eden**. Também procura o jogo no Citron, Sudachi, suyu, yuzu e torzu, mas não foi testado neles. Ryujinx não funciona.
- Ele só **lê** a memória do emulador; não muda o jogo nem o emulador.
