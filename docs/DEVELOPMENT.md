# Разработка и сборка

## Проверка из чистого каталога

Среда переноса — Windows, Windows PowerShell 5.1, .NET Framework 4.8 с WPF и `Framework64\v4.0.30319\csc.exe`, Orca 1.4.324, Codex CLI 0.180.0 из WinGet. Для сквозного теста подходит Node.js 20+ или встроенный Node настольной Orca. Для обычной сборки готовая иконка уже есть в репозитории. Python с Pillow нужен только для её перерисовки.

Из корня проекта запустите одну из команд

```powershell
# При разработке
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-Project.ps1

# Для согласованного снимка плагина и установщика
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-Project.ps1 -Release
```

Скрипт копирует исходники во временный каталог, выполняет `build.cmd test`, `orca plugin validate`, `orca plugin check`, `orca plugin test` и `tests/integration.mjs`. После проверки удаляется только созданная копия. Реальные облачные подключения для проверки не нужны. Сквозной тест явно ищет Windows-бинарник Codex в каталоге WinGet. У самого плагина есть дополнительные пути поиска. Это различие важно, если меню работает, а тест не находит CLI.

Режим `-Release` дополнительно сверяет версию, идентификатор, разрешения, хеши Orca и все шесть файлов пакета. Если у версии есть каталог в `releases/`, проверяются контрольная сумма и содержимое архивного EXE. Временная сборка установщика также проходит проверку встроенных ресурсов. Установка в рабочую Orca не запускается.

## Карта кода

| Задача | Где смотреть |
| --- | --- |
| Кнопка, команды и подключение worker | [orca-plugin.json](../plugin/orca-plugin.json), [main.mjs](../plugin/main.mjs) |
| Получение списка, правила выбора и валидация | [providers.mjs](../plugin/providers.mjs) |
| Запуск Codex, обмен JSON по stdio, хранение защищённых данных | [runtime.mjs](../plugin/runtime.mjs) |
| Окно, тема, привязка к Orca, ввод и строки | [Menu.xaml](../plugin/native/Menu.xaml), [MenuView.cs](../plugin/native/MenuView.cs), [Rows.cs](../plugin/native/Rows.cs), [Anchor.cs](../plugin/native/Anchor.cs), [Program.cs](../plugin/native/Program.cs) |
| Защита новых ключей и отдельная программа для Codex | [Protect.cs](../plugin/native/Protect.cs), [ProviderAuth.cs](../plugin/native/ProviderAuth.cs) |
| Тесты логики, WPF и временного профиля | [main.test.ts](../plugin/main.test.ts), [MenuTests.cs](../plugin/tests/MenuTests.cs), [integration.mjs](../plugin/tests/integration.mjs) |
| Поиск Orca, проверка пакета, окно установки | [OrcaHost.cs](../installer/OrcaHost.cs), [Package.cs](../installer/Package.cs), [SetupWindow.cs](../installer/SetupWindow.cs), [Window.xaml](../installer/Window.xaml) |

### Контракт с Codex

Worker вызывает `modelProvider/list`. Перед переключением он проверяет текущую запись и `canChangeDefault`, вызывает `modelProvider/default/set` и снова запрашивает список. При добавлении `config/value/write` создаёт отдельную запись с новым ID вида `orca_<32 hex>`. Смена по умолчанию выполняется только после сохранения и проверки записи, если пользователь отметил соответствующее поле.

Для подключения с ключом форма WPF передаёт только защищённые данные. Codex получает путь к программе авторизации и идентификатор. Программа и файлы DPAPI в `%LOCALAPPDATA%\Codex-AgentRouter\Providers` должны переживать обновления плагина. При тайм-ауте записи результат может быть неизвестен. Сохранённый ключ нельзя автоматически удалять, пока не подтверждено отсутствие записи.

### Какие проверки что подтверждают

- `orca plugin check` проверяет манифест и компоненты Orca. Нативное меню отдельно проверяют тесты WPF в `build.cmd test`.
- Сквозной тест создаёт временный `CODEX_HOME` и локальный сервер на `127.0.0.1`. Он проверяет добавление, переключение, возврат, авторизацию тестового запроса и обнаружение внешнего изменения. Доступность внешнего API этим тестом не измеряется.
- Для ручного просмотра меню полезны [эталон списка](images/verified-menu.png) и [эталон формы](images/verified-form.png). Временная копия `build.cmd test` принимает вторым аргументом существующую папку для изображений состояний WPF.

## Подготовка следующего выпуска

1. Внесите изменения в `plugin/` и тесты. Запустите обычную проверку. Изменения исходников закономерно нарушают совпадение с замороженным пакетом предыдущего выпуска.
2. Согласуйте версию в `plugin/orca-plugin.json`, `plugin/runtime.mjs`, `installer/Package.cs`, `installer/SetupWindow.cs`, `installer/setup.manifest` и документации. Создайте проверенную сборку нативных EXE через `plugin\build.cmd test`. При подготовке выпуска эта команда **заменит оба EXE в plugin/native**.
3. В `installer/package/` перенесите только `orca-plugin.json`, `main.mjs`, `providers.mjs`, `runtime.mjs` и два EXE из `native/` с сохранением пути. Сравните с содержимым `plugin/`. В [Build.ps1](../installer/Build.ps1) укажите проверенные SHA-256 всех шести файлов.
4. Получите оба хеша содержимого командами ниже. В `Package.cs` значению `FullIdentity` соответствует `plugin/`, значению `Identity` — `installer/package/`. Обновляйте эти константы только после проверки состава и прав. Даже комментарий или перевод строки внутри плагина меняет хеш. Новая компиляция .NET Framework также может изменить байты EXE.

```powershell
orca plugin inspect .\plugin --json
orca plugin inspect .\installer\package --json
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-Project.ps1 -Release
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\installer\Build.ps1
```

5. Готовый файл окажется в `installer/bin/`. Для нового выпуска выполните проверку установки в отдельном профиле, повторного запуска и включения отключённого плагина. Вспомогательные файлы [qa/](../installer/qa/) рассчитаны на специально подготовленное окружение. Они могут установить плагин и не входят в обычную проверку.
6. Сохраните проверенный EXE и `SHA256SUMS` в отдельном каталоге новой версии под `releases/`. Повторите `-Release` и зафиксируйте результаты в [истории](HISTORY.md). Существующие выпуски оставьте без изменений.

## Контрольные значения 2.0.1

| Объект | Значение |
| --- | --- |
| `plugin/`, 18 файлов, Orca `contentHash` | `ae4baac2de7cafad72596970245cccf8fc8d5af8831496d6de01795de90f900b` |
| `installer/package/`, 6 файлов, Orca `contentHash` | `6598a8b9b91507db08b4298966ff7b96e54afa9e8a90f26773f6fda4846519e2` |
| Готовый EXE, 159 232 байта | [SHA-256 оригинального файла](../releases/2.0.1/SHA256SUMS) |

Исходное расположение установленного плагина зафиксировано Orca. Регистрация этого репозитория в списке проектов не меняет источник работающего плагина. При следующем выпуске используйте штатное обновление Orca после сверки пути, версии, разрешений и хеша. Для сравнения достаточно `orca plugin list --json` и `orca plugin inspect .\plugin --json`.
