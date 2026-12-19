<div align="center">

<h1>SisyaTools</h1>

<p>
  <strong>Портативная консольная утилита для обслуживания Windows 10</strong><br>
  Пользователи, файлы, старые профили, домен и сеть — в одном файле без установки
</p>

<p>
  <sub><code>v1.4.1</code> &nbsp;·&nbsp; 355 КБ &nbsp;·&nbsp; Windows 10 x86 / x64 &nbsp;·&nbsp; .NET Framework 4.6+ &nbsp;·&nbsp; MIT</sub>
</p>

<br>

<a href="https://github.com/extrymi/SisyaTools/releases/latest/download/SisyaTools.exe">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/download-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/download.svg">
    <img src="docs/download.svg" width="268" alt="Скачать SisyaTools.exe для Windows">
  </picture>
</a>

<p>
  <a href="https://github.com/extrymi/SisyaTools/releases/latest">Что нового</a>
  &nbsp; · &nbsp; <a href="https://github.com/extrymi/SisyaTools/releases/latest/download/SisyaTools.exe.sha256">SHA-256</a>
  &nbsp; · &nbsp; <a href="docs/guide.md">Руководство</a>
  &nbsp; · &nbsp; <a href="https://github.com/extrymi/SisyaTools/releases">Все версии</a>
</p>

<br>

<img src="docs/menu.svg" width="900" alt="Главное меню SisyaTools 1.4.1 с шестью пунктами, включая «Повторить очистку»">

<p><sub>Пункт 6 «Повторить очистку» появляется автоматически, только когда на компьютере есть незавершённые задания.</sub></p>

</div>

<br>

## Возможности

<table>
  <tr>
    <td width="50%" valign="top">
      <strong><a href="docs/guide.md#карточка-и-создание">Пользователи и сеансы</a></strong><br>
      Создание и переименование локальных учёток, сброс паролей, группы по SID, завершение сеансов и пакетное удаление.
    </td>
    <td width="50%" valign="top">
      <strong><a href="docs/guide.md#файлы-и-папки">Файлы и старые профили</a></strong><br>
      Удаление файлов и папок без корзины, поиск <a href="docs/guide.md#старые-профили">старых профилей</a> и <a href="docs/guide.md#повторить-очистку">очередь повтора</a> после перезагрузки.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <strong><a href="docs/guide.md#сеть">Сеть и диагностика</a></strong><br>
      IPv4, DNS, прокси пользователей, редактор <code>hosts</code> с резервной копией, диагностика DHCP и внешний IP.
    </td>
    <td width="50%" valign="top">
      <strong><a href="docs/guide.md#выход-из-домена">Домен и защита системы</a></strong><br>
      Переход из Active Directory в <code>WORKGROUP</code>, защита активного сеанса, последнего администратора и системных путей.
    </td>
  </tr>
</table>

<br>

<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/account.svg"><img src="docs/account.svg" width="100%" alt="Карточка создания локального пользователя в SisyaTools"></a><br>
      <sub>Карточка создания локальной учётной записи</sub>
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/network.svg"><img src="docs/network.svg" width="100%" alt="Раздел «Сеть» в SisyaTools с параметрами адаптера и командами"></a><br>
      <sub>Параметры адаптера и инструменты раздела «Сеть»</sub>
    </td>
  </tr>
</table>

<br>

## Быстрый старт

1. Запустите `SisyaTools.exe` (можно прямо с флешки — оставьте её подключённой до выхода).
2. Подтвердите запрос Windows (нужны права администратора).
3. Перемещайтесь стрелками и нажмите **Enter**, либо сразу нажмите цифру на основном ряду или NumPad. **Esc** возвращает назад.

> [!IMPORTANT]
> **Удаление выполняется без корзины.** Заранее сохраните нужные файлы и открытые документы всех пользователей. Если программа запрашивает **F9**, клавиша **Enter** её не заменит. Когда предупреждение не помещается в окно, подтверждение блокируется.

## Прозрачность и надёжность

- **Один переносимый EXE.** Не требует установщика, не ставит служб, не оставляет фоновых процессов и не собирает телеметрию.
- **Контроль перед изменениями.** В редакторах сети, `hosts` и учётных записей **F10** сначала показывает сводку «Было → станет», и только потом изменения применяются.
- **Открытый код и проверки.** Собирается из исходников штатным `build.cmd` и проходит по **931** автоматической проверке для x86 и AnyCPU в [GitHub Actions](https://github.com/extrymi/SisyaTools/actions).

<details>
<summary>Как проверить подлинность файла (SHA-256)</summary>

EXE не имеет коммерческой цифровой подписи. Перед запуском в папке с файлом выполните команду в PowerShell:

```powershell
Get-FileHash .\SisyaTools.exe -Algorithm SHA256
```

Сравните значение `Hash` с содержимым `SisyaTools.exe.sha256` из того же [выпуска](https://github.com/extrymi/SisyaTools/releases/latest) (регистр букв не важен). Если суммы различаются — не запускайте файл.

</details>

<details>
<summary>Требования и сборка из исходников</summary>

- **Система:** Windows 10 x86 или x64 с предустановленным .NET Framework 4.6 или новее (совместимость с Windows 11 учитывается по возможности, полная проверка не проводилась).
- **Сборка:** на Windows запустите `build.cmd` из корня проекта — скрипт соберёт `out\SisyaTools.exe`, прогонит тесты x86 и AnyCPU и создаст `out\SisyaTools.exe.sha256`.
- **Подробнее:** [методика тестирования](TESTING.md) и [границы проверки](docs/guide.md#границы-проверки).

</details>

---

<p align="center">
  <sub>
    <a href="docs/guide.md">Руководство</a>
    &nbsp;·&nbsp; <a href="docs/guide.md#как-пользоваться">Все клавиши</a>
    &nbsp;·&nbsp; <a href="docs/guide.md#файл-hosts">Редактор hosts</a>
    &nbsp;·&nbsp; <a href="docs/guide.md#журнал-ошибок">Журнал ошибок</a>
    &nbsp;·&nbsp; <a href="TESTING.md">Тестирование</a>
    &nbsp;·&nbsp; <a href="LICENSE">MIT License</a>
  </sub>
</p>
