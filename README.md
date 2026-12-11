# WarpXray

**Telegram:** [@dagneuxproxy](https://t.me/dagneuxproxy) — новости, сборки, поддержка

![Главный экран](docs/home.png)

Портативный клиент **WARP (AmneziaWG) + Xray/VLESS** для Windows на нативном WPF (.NET 10).
Одна кнопка на главной: поднимает WARP, пингует серверы **через WARP**, сортирует по пингу и подключает лучший.

![Серверы](docs/servers.png)

## Что умеет

- **Одна кнопка** «Подключить / Отключить» с анимациями. Первый запуск: WARP → пинг через WARP → лучший сервер по сортировке.
- **Цепочка**: mihomo поднимает WARP/AWG в TUN, xray держит узел подписки, трафик узла идёт через WARP по правилу `PROCESS-NAME,xray.exe → AWG`.
- **Подписки** (Clash YAML или список vless/vmess/ss/trojan-ссылок): добавление по ссылке, обновление, удаление, автообновление по расписанию, сортировка по пингу.
- **WarpScout**: регистрация WARP-аккаунта, скан endpoint'ов (AmneziaWG + пинг внутри туннеля), генерация готового mihomo-конфига с TUN.
- **Протокол и обход DPI**: выбор транспорта `awg` / `awg31` (AmneziaWG 3.1) / `masque`; если дефолтные параметры обфускации не проходят, приложение само запускает `warpscout find-junk`, сохраняет найденный набор (`jc/jmin/jmax` + I1) и повторяет скан.
- **Маршрутизация**: правка секции `rules` в YAML (процессы/домены → `DIRECT` / `AWG` / `AWG-PROXY`), сохранённые правила автоматически добавляются в новые конфиги.
- **Режим «Без WARP»**: поднимается только xray-узел (socks `127.0.0.1:10808`), без mihomo/TUN/прав администратора. Перехвата трафика нет — приложения должны сами ходить в socks.
- **Трей**: закрытие прячет окно, VPN продолжает работать; выход — из меню значка.
- Проверка цепочки: WARP, сервер, сравнение внешнего IP напрямую и через VPN.

## Требования

- Windows 10/11 x64.
- **Права администратора** для TUN (весь трафик через VPN). Без них приложение предложит перезапуск через UAC.
- Ядра в папке `cores` рядом с `WarpXray.exe`:
  - `mihomo.exe` — [MetaCubeX/mihomo](https://github.com/MetaCubeX/mihomo/releases)
  - `xray.exe` — [XTLS/Xray-core](https://github.com/XTLS/Xray-core/releases)
  - `warpscout.exe` — генератор WARP-конфигов (используется для скан/регистрации)
  - `wintun.dll`, `geoip.dat`, `geosite.dat` — рядом с ядрами

Комплект ядер в релизном архиве: **mihomo 1.19.34**, **Xray 26.11.9**, **warpscout 0.19.0**, wintun 0.14.1.

Готовый архив со ядрами лежит в **Releases** — распаковал и запустил.

## Сборка

```powershell
# из корня репозитория
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

Или вручную:

```powershell
dotnet publish .\src\WarpXray\WarpXray.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o .\out
```

Сборка self-contained: .NET на машине не нужен. Скопируйте в `out` папку `cores` и запускайте `WarpXray.exe`.

## Данные

По умолчанию — `%APPDATA%\WarpXray` (`state.json`, `configs\`, `logs\`, `subscriptions\`).
Если рядом с exe положить пустой файл `portable.flag`, данные будут храниться в `.\data` (полностью портативно).

## Диагностика из командной строки

| Ключ | Что делает |
|---|---|
| `--selftest` | самотест (разбор ссылок, YAML, TUN, пинг, подписки) → `selftest.txt` |
| `--flowtest` | реальный запуск ядра, порт, остановка → `flowtest.txt` |
| `--uitest` | строит все разделы окна → `uitest.txt` |
| `--subtest <url>` | проверка подписки и пинга через узел → `subtest.txt` |
| `--subauto` | прогон автообновления подписок → `subauto.txt` |
| `--subcrud` / `--profilecrud` | добавление/удаление подписки и профиля (только portable-копия) |
| `--nodeonly` | подключение узла без WARP → `nodeonly.txt` |
| `--yamlcheck <file>` | проверка YAML-конфига |
| `--chainprobe <yaml> <uri>` | проверка цепочки WARP → узел |
| `--warpscout` | проверка warpscout |
| `--warpjunk` | прогон авто-подбора обхода (find-junk → скан) → `warpjunk.txt` |
| `--updatetest [--install]` | проверка обновлений ядер |
| `--shot <file.png> [--section home\|servers\|routing\|settings]` | скриншот окна без внешней автоматизации |

## Структура

```
src/WarpXray/
  Core/      — ядра (mihomo/xray), конфиги, подписки, пинг, цепочка, диагностика
  Views/     — экраны: главная (одна кнопка), серверы, маршрутизация, настройки
  Styles/    — тема WPF
scripts/     — сборка
docs/        — скриншоты
```

## Честные ограничения

- WARP-ключи и подписки — ваши личные данные, в репозитории их нет.
- `warpscout.exe` — сторонняя утилита, распространяется отдельно.
- TUN без прав администратора не работает: приложение это проверяет и не делает вид, что «подключено».
- В режиме «Без WARP» системного перехвата нет: только локальный socks-порт.
- Проект не собирает телеметрию и не ходит никуда, кроме ваших подписок и обновлений ядер.

## Связь

- Telegram: **[t.me/dagneuxproxy](https://t.me/dagneuxproxy)** — обновления, вопросы, баги.
  Ссылка есть и в приложении: **«Ещё → Канал в Telegram»**.
- Issues: [github.com/d1antes/WarpXray/issues](https://github.com/d1antes/WarpXray/issues)

## Лицензия

См. файл [LICENSE](LICENSE). Коротко: код открыт для просмотра и личного использования,
но распространять форки, перепродавать и выпускать свои сборки под своим именем нельзя.