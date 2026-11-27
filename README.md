<div align="center">

<img src="./docs/logo.png" width="96" alt="Zapret UI Logo" />

# Zapret UI

**Современный, понятный и красивый графический интерфейс для [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) на базе [bol-van/zapret](https://github.com/bol-van/zapret) с интегрированным [tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy)**

[![Version](https://img.shields.io/badge/Zapret%20UI-v0.4.0-6366F1?style=for-the-badge)](./CHANGELOG.md)
[![Core](https://img.shields.io/badge/Core-v1.10.4-38BDF8?style=for-the-badge)](./docs/UPSTREAM_README.md)
[![TG Proxy](https://img.shields.io/badge/TG%20Proxy-v1.12.0-22D3EE?style=for-the-badge)](./tg-ws-proxy/LICENSE)
[![Platform](https://img.shields.io/badge/OS-Windows%20%7C%20Linux%20%7C%20macOS-A855F7?style=for-the-badge)](#-установка-и-сборка)
[![License](https://img.shields.io/badge/License-MIT-10B981?style=for-the-badge)](./LICENSE.txt)

<p>
  <a href="https://dalink.to/midoryka">
    <img src="https://img.shields.io/badge/Поддержать%20проект-dalink.to%2Fmidoryka-EC4899?style=for-the-badge&logo=heart&logoColor=white" alt="Поддержать проект" />
  </a>
</p>

</div>

---

## О проекте

**Zapret UI** — это полноценный графический форк `zapret-discord-youtube`, созданный для того, чтобы любой пользователь мог запускать, настраивать и подбирать стратегии обхода блокировок **в один клик, без работы с терминалом и консольными `.bat`-меню**.

При этом **оригинальное ядро сохранено полностью без изменений**: `bin/winws.exe`, `WinDivert64.sys`, `*.bin`-сигнатуры, `lists/*`, `utils/*` и все 22 оригинальные конфигурации `general*.bat` работают точно так же, как в оригинальном репозитории.

### Скриншоты

<div align="center">

| Тёмная тема (`Midnight Bloom`) | Светлая тема (`Sky Bloom`) |
| :---: | :---: |
| <img src="./docs/screenshots/dashboard-dark.png" alt="Zapret UI Dark Mode" width="460" /> | <img src="./docs/screenshots/dashboard-light.png" alt="Zapret UI Light Mode" width="460" /> |

<details>
<summary>Интегрированный TG Proxy (tg-ws-proxy) — тёмная и светлая темы</summary>
<br />

| TG Proxy (`Midnight Bloom`) | TG Proxy (`Sky Bloom`) |
| :---: | :---: |
| <img src="./docs/screenshots/tgproxy-dark.png" alt="TG Proxy Dark Mode" width="460" /> | <img src="./docs/screenshots/tgproxy-light.png" alt="TG Proxy Light Mode" width="460" /> |

</details>

<details>
<summary>Редактор списков доменов, IP и Hosts</summary>
<br />
<img src="./docs/screenshots/lists-dark.png" alt="Zapret UI Lists Editor" width="760" />
</details>

</div>

---

## Возможности

- **Свободный доступ в один клик:** понятный статус (`Обход Запущен` / `Обход Деактивирован`), переключение между **Обычным запуском (Standalone)** и **Службой ОС (Автозапуск)** без перезаписи оригинальных `.bat`.
- **Интегрированный TG Proxy (`tg-ws-proxy` v1.12.0) и быстрый переключатель программ:** сегментированный переключатель **`Zapret | TG Proxy`** и кнопка быстрого запуска прямо в правом верхнем углу. Автоматически поднимает локальный WebSocket/HTTP2 мост (`127.0.0.1:1443`) с `dd`/`ee` (Fake TLS) секретами, кнопкой **«Открыть в Telegram»** (`tg://proxy`), живой статистикой трафика, настройкой `DC:IP`, Cloudflare Proxy fallback и автозапуском — работает автономно даже без прав администратора.
- **Тёмная (`Midnight Bloom`) и светлая (`Sky Bloom`) темы + `RU / EN`:** стеклянный дизайн в стиле Windows Bloom с мгновенным переключением языка и темы, сворачиванием в системный трей и защитой от повторного запуска.
- **Расширенные списки обхода из коробки:** в дополнение к Discord и YouTube добавлены домены и подтверждённые CIDR-подсети **Telegram (TG)**, **Spotify**, **X (Twitter)** и **Instagram** (`IPSet` активен в режиме `Loaded` и сохраняет эти подсети при обновлении с GitHub).
- **Умный каталог стратегий:** динамически читает все `general*.bat`, показывает теги техник (`Multisplit`, `Fake TLS`, `BadSeq`, `SeqOvl`), позволяет просмотреть правила фильтрации, создать свой пресет или заменить активные фейк-пакеты (`ACTIVE_DISCORD_UDP.bin`, `ACTIVE_GAME_UDP.bin`).
- **Автоподбор и тесты:** графический аналог `test zapret.ps1` со стандартным тестом (`HTTP/TLS + Ping`) и `DPI TCP 16-20`, живой таблицей результатов и выбором лучшей стратегии в один клик.
- **Списки и `hosts`:** быстрое добавление доменов/IP без ручной правки файлов и сверка системного `hosts` с `.service/hosts`.
- **Диагностика и автоисправление:** проверка `WinDivert64.sys`, прав администратора, `BFE`, `TCP Timestamps`, `DoH`, конфликтов (`GoodbyeDPI`, `AdGuard`, `Killer`, `SmartByte`, `Check Point`, `VPN`, кириллица в пути, `OneDrive`), а также очистка кэша Discord.

---

## Установка и сборка

### Windows (рекомендуется)

1. Скачайте готовый установщик **`ZapretUI-Setup-0.4.0.exe`** (или портативный архив) со страницы **[Releases](../../releases)** — либо соберите локально из исходников:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-tgproxy.ps1
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-windows.ps1
   ```
2. После сборки готовые файлы появятся в `dist\windows\`:
   - `ZapretUI-Setup-0.4.0.exe` — автономный установщик (включает `ZapretUI.exe`, оригинальное ядро `zapret` и автономный бинарник `bin\tg-ws-proxy.exe`).
   - `ZapretUI-Portable\ZapretUI.exe` — портативная версия без установки.

> [!WARNING]
> **Антивирусы и WinDivert:** драйвер `WinDivert64.sys` перехватывает сетевые пакеты на уровне ОС и может вызывать ложные срабатывания антивирусов (`Not-a-virus:RiskTool.Multi.WinDivert`). Добавьте папку установки (например, `C:\ZapretUI-031`) в исключения антивируса. Подробнее — в [оригинальном README](./docs/UPSTREAM_README.md).

---

### Linux и macOS

Поскольку `winws.exe` и драйвер `WinDivert64.sys` предназначены только для Windows, в Zapret UI реализованы нативные кроссплатформенные адаптеры ядра:

| Платформа | Движок | Как работает | Ограничения |
| :--- | :--- | :--- | :--- |
| **Windows** | `winws.exe` + `WinDivert` | Полный перехват TCP/UDP и служба Windows | Требует прав администратора (UAC) |
| **Linux** | `nfqws` (`nftables`/`iptables`) или `tpws` | Трансляция правил `.bat` в `nfqws` + `NFQUEUE 200` и служба `systemd` | Требует установки бинарников `nfqws`/`tpws` |
| **macOS** | `tpws` (`SOCKS5` + `LaunchAgent`) | Трансляция TCP-правил в локальный `SOCKS5` (`127.0.0.1:1080`) | Только TCP (`HTTP/TLS`); аппаратный raw UDP desync на macOS отсутствует |

Для установки официальных бинарников [bol-van/zapret](https://github.com/bol-van/zapret) (`nfqws` / `tpws`) и сборки UI на Linux / macOS:
```bash
chmod +x ./scripts/install-zapret-bins.sh ./scripts/build-unix.sh
./scripts/install-zapret-bins.sh
./scripts/build-unix.sh
```

---

## Архитектура проекта

```text
├── bin/                   # winws.exe, WinDivert, .bin-фейки и (при сборке) tg-ws-proxy.exe
├── tg-ws-proxy/           # Интегрированный движок Telegram WS/HTTP2 моста (Flowseal/tg-ws-proxy)
├── lists/                 # Списки доменов и IP (включая TG, Spotify, X, Instagram)
├── .service/              # Метаданные версии, эталонный hosts и ipset-extra.txt
├── utils/                 # targets.txt, test zapret.ps1 и отчёты тестирования
├── general*.bat           # Все 22 оригинальные стратегии обхода (не изменены)
├── service.bat            # Оригинальный менеджер служб
├── scripts/               # Скрипты сборки под Windows, Linux и macOS (+ build-tgproxy.ps1)
└── src/
    ├── ZapretUI.Core/     # Парсер стратегий, TgProxyService, списки, диагностика, тесты, OS-адаптеры
    ├── ZapretUI.Server/   # Локальный ASP.NET Core API (SSE + токен-защита + Web UI)
    ├── ZapretUI.Desktop/  # Нативная оболочка (Photino.NET + системный трей Windows)
    ├── ZapretUI.Installer/# Автономный графический установщик Setup.exe для Windows
    └── ZapretUI.Tests/    # Модульные и интеграционные тесты (xUnit)
```

### Запуск тестов

```powershell
dotnet test .\src\ZapretUI.Tests\ZapretUI.Tests.csproj
```

---

## Благодарности и лицензия

- Оригинальный движок: **[bol-van/zapret](https://github.com/bol-van/zapret)** (MIT License)
- Базовая сборка стратегий: **[Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube)** (MIT License)
- Telegram WebSocket/HTTP2 мост: **[Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy)** (MIT License, см. [tg-ws-proxy/LICENSE](./tg-ws-proxy/LICENSE))
- Перехват трафика на Windows: **[basil00/WinDivert](https://github.com/basil00/WinDivert)** (LGPLv3 / GPLv2)

Подробные условия лицензий приведены в файле [LICENSE.txt](./LICENSE.txt).

Если проект оказался полезен, вы можете **[поддержать развитие Zapret UI](https://dalink.to/midoryka)** ❤️
