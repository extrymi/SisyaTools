<h1 align="center">SisyaTools</h1>

<p align="center">
  Управление пользователями, файлами и сетью в Windows 10<br>
  <sub>Один EXE для x86 и x64 · Без установки</sub>
</p>

<p align="center">
  <a href="https://github.com/extrymi/SisyaTools/releases/latest/download/SisyaTools.exe"><img src="docs/download.svg" width="270" alt="Скачать SisyaTools.exe для Windows"></a>
</p>

<p align="center">
  <a href="https://github.com/extrymi/SisyaTools/releases/latest">Что нового</a>
  &nbsp; · &nbsp; <a href="https://github.com/extrymi/SisyaTools/releases/latest/download/SisyaTools.exe.sha256">SHA-256</a>
  &nbsp; · &nbsp; <a href="docs/guide.md">Руководство</a>
  &nbsp; · &nbsp; <a href="https://github.com/extrymi/SisyaTools/releases">Все версии</a>
</p>

## Быстрый старт

Откройте `SisyaTools.exe` и подтвердите запрос Windows. Нужны права администратора и .NET Framework 4.6 или новее. Можно запускать прямо с флешки — оставьте её подключённой до выхода.

Выберите пункт стрелками и нажмите <kbd>Enter</kbd>. Для быстрого перехода нажмите цифру на клавиатуре или NumPad. <kbd>Esc</kbd> возвращает назад.

![Главное меню SisyaTools. Все шесть пунктов, включая «Повторить очистку» с одним заданием.](docs/menu.svg)

<p align="center"><sub>Пункт 6 «Повторить очистку» виден, только когда на компьютере есть незавершённые задания.</sub></p>

<p align="center">
  <a href="docs/account.svg"><img src="docs/account.svg" width="49%" alt="Создание локальной учётной записи в SisyaTools"></a>
  <a href="docs/network.svg"><img src="docs/network.svg" width="49%" alt="Параметры адаптера и команды раздела «Сеть»"></a>
</p>

## Что можно сделать

- **[Пользователи](docs/guide.md#карточка-и-создание)** — создать учётную запись, сменить пароль, изменить группы или завершить сеанс.
- **[Файлы и профили](docs/guide.md#файлы-и-папки)** — удалить папку, найти [старые профили](docs/guide.md#старые-профили) или [продолжить очистку](docs/guide.md#повторить-очистку).
- **[Сеть](docs/guide.md#сеть)** — настроить IP, DNS и прокси, изменить hosts или [проверить подключение](docs/guide.md#диагностика-и-внешний-ip).
- **[Домен](docs/guide.md#выход-из-домена)** — проверить членство в домене и перевести компьютер в WORKGROUP.

> **Удаление без корзины.** Заранее сохраните нужные файлы и открытые документы всех пользователей. Если программа запрашивает <kbd>F9</kbd>, клавиша <kbd>Enter</kbd> её не заменит.

<details>
<summary>Как проверить скачанный файл</summary>

В папке с EXE откройте PowerShell и выполните команду.

```powershell
Get-FileHash .\SisyaTools.exe -Algorithm SHA256
```

Сравните `Hash` с суммой в `SisyaTools.exe.sha256` из того же выпуска. Регистр букв не важен. Если суммы различаются, не запускайте файл.

</details>

---

[Все клавиши](docs/guide.md#как-пользоваться) · [Редактор hosts](docs/guide.md#файл-hosts) · [Журнал ошибок](docs/guide.md#журнал-ошибок) · [Сборка](docs/guide.md#сборка) · [Тестирование](TESTING.md)
