# Shared GPT Chat · Windows setup

[Русский](#ru) · [English](#en) · [Build inputs / Параметры сборки](#build)

<a id="ru"></a>
## Установка и обновление

Запустите `SharedGPT-Setup-1.7.2-x64.exe` под своей учётной записью Windows. Выберите язык мастера. Для установки в стандартную папку `%LOCALAPPDATA%\Programs\SharedGPT` права администратора не нужны. Ярлык в меню «Пуск» можно отключить. Создание ярлыка на рабочем столе и запуск программы в конце установки включаются вручную.

**Если установлена 1.7.0 или 1.7.1**, один раз запустите мастер 1.7.2. В этих двух версиях при закрытии программы помощник обновления аварийно завершается до замены файлов. Даже если обновление отмечено как готовое, закрытие окна не установит его.

Завершите задачи и передачи, отправьте или уберите черновики и закройте программу и Codex. Запустите `SharedGPT-Setup-1.7.2-x64.exe` и установите программу в прежнюю папку. **Удалять старую версию не нужно.** Откройте программу и проверьте, что в разделе **Настройки → Обновления** указана версия 1.7.2.

**Переносимая копия.** Скачайте полный архив `SharedGPT-Windows-x64.zip` из выпуска 1.7.2. Закройте программу и Codex и замените все восемь файлов в прежней папке. Откройте `Общий чат GPT.exe`. Кнопка **Обновить** в переносимой копии запускает мастер установки.

- **Переход с ZIP.** Закройте приложение. Оставьте прежнюю папку до завершения переноса. Установите программу в отдельную папку, откройте её и выберите «ChatGPT Classic и Codex» → «Подключить Codex» → «Подключить». Если оба модуля прошли проверку и подключение стандартное, сверьте пути и нажмите «Перенести». Перезапустите Codex. Если автоматический перенос недоступен, проверьте настройки MCP в Codex. Сам установщик не меняет подключение.
- **С версии 1.5.0, 1.5.1 или 1.6.0** завершите передачи файлов и выберите **Обновления → Обновить**. Программа откроет мастер с параметром `/NORESTART`. Проверьте прежнюю папку и продолжите установку. Для перехода с 1.4.1 или переустановки закройте программу и запустите скачанный установщик вручную. Если файл занят, закройте использующую его программу и повторите попытку. При сохранении пути переподключать Codex не требуется.

**Начиная с установленной версии 1.7.2** можно разрешить обновление файлов при обычном выходе. Когда доступен совместимый пакет, откройте **Настройки → Обновления**. Для одного обновления нажмите **При выходе**. Для автоматических обновлений включите **Проверять при запуске и каждые 6 часов** и **Обновлять файлы программы при выходе**.

Дождитесь готовности файлов. Завершите вход, задачи и передачи, отправьте или уберите черновики и закройте главное окно. После успешной замены файлов программа сама перезапустится и покажет изменения. Если пакет не подходит или не прошёл проверку, программа отложит обновление без загрузки установщика.

- **Удаление.** Если Codex подключён, сначала запустите `Отключить Codex.cmd` из папки установки и закройте Codex. Чтобы завершить сеанс на этом компьютере, выйдите из аккаунта в приложении перед удалением. Закройте приложение и удалите его через «Установленные приложения» Windows. Удаление сохраняет папку `%LOCALAPPDATA%\SharedGPTChat` с выбором языка и данными входа, если сеанс сохранён.

Программа проверяет подписи манифестов и контрольные суммы установщика или пакета изменений. [Подпись издателя Windows](../docs/Windows-signing.md#русский) оформляется отдельно. При прямой загрузке используйте официальный выпуск и сверьте SHA-256 именно установщика.

<a id="en"></a>
## Install and update

Run `SharedGPT-Setup-1.7.2-x64.exe` under your Windows account and choose a language. The default folder is `%LOCALAPPDATA%\Programs\SharedGPT`. Setup runs without administrator privileges. You can skip the Start menu shortcut. The desktop shortcut and launching the app at the end of setup are both opt-in.

**If 1.7.0 or 1.7.1 is installed**, run the 1.7.2 setup wizard once. In both older versions, the update helper stops before it can replace files. Closing the window will not apply the update even if the app shows that it is ready.

Finish tasks and transfers, send or clear drafts and close the app and Codex. Run `SharedGPT-Setup-1.7.2-x64.exe` and select the existing installation folder. **You do not need to uninstall first.** Reopen the app and check that **Settings → Updates** shows version 1.7.2.

**Portable copy.** Download the full `SharedGPT-Windows-x64.zip` from release 1.7.2. Close the app and Codex and replace all eight files in the original folder. Open `Общий чат GPT.exe`. The **Update** button in a portable copy starts the setup wizard.

- **Moving from a ZIP.** Close the app. Keep the old folder until the connection has moved. Install into a separate folder. Open the installed app and choose **ChatGPT Classic and Codex → Connect Codex → Connect**. For a standard connection with a recognized old module and the verified current module, check the paths and select **Move**. Restart Codex. If the move is unavailable, review your MCP settings in Codex. Setup itself leaves Codex settings alone.
- **From 1.5.0, 1.5.1 or 1.6.0**, finish transfers and choose **Updates → Update**. The app opens the wizard with `/NORESTART`. Check the previous installation folder and proceed. To upgrade from 1.4.1 or reinstall manually, close the app first and run the downloaded installer. If a file is in use, close the program using it and retry. Codex keeps its existing connection when the path stays the same.

**Starting with an installed 1.7.2 copy**, you can allow file updates on a normal exit. When a compatible package is available, open **Settings → Updates**. Select **Apply on exit** for a single update. For automatic updates, enable **Check at startup and every 6 hours** and **Update app files on exit**.

Wait until the files are ready. Finish signing in and wait for tasks and transfers to complete. Send or clear drafts and close the main window. After a successful file update, the app restarts automatically and shows what changed. If the package is unavailable or verification fails, the app defers the update without downloading the installer.

- **Uninstalling.** If connected, run `Disconnect Codex.cmd` in the installation folder first and close Codex. Sign out in the app before uninstalling to end your session on this PC. Close the app and remove it through Windows **Installed apps**. Uninstall keeps `%LOCALAPPDATA%\SharedGPTChat`, including your language preference and any saved session.

The app checks manifest signatures and hashes for the installer or patch. [Windows publisher signing](../docs/Windows-signing.md#english) is separate. For a direct download, use the official release and check the SHA-256 listed for the installer.

<a id="build"></a>
## Build inputs / Параметры сборки

For release maintainers. Use Inno Setup 6.7.4 with `Languages\Russian.isl` and the repository's `desktop\app.ico`. Keep `SharedGPT.iss` in UTF-8 with BOM. Verify the Windows ZIP against the approved release hash, extract it to a new directory, then pass the SHA-256 of each original ZIP entry to ISCC. Each hash has 64 hex digits. The compiler checks all eight files and the Windows app's four-part file version before packaging.

Для сборки выпуска используйте Inno Setup 6.7.4 с `Languages\Russian.isl` и значок `desktop\app.ico`. Сохраните кодировку UTF-8 с BOM у `SharedGPT.iss`. Проверьте SHA-256 всего Windows ZIP по принятому выпуску и распакуйте в новую папку. Передайте ISCC хеши исходных записей ZIP, по 64 шестнадцатеричные цифры. Компилятор проверит все восемь файлов и версию EXE. Смена переводов строк в CMD изменит проверяемые байты.

Run [Build-Setup.ps1](Build-Setup.ps1) from the repository root in PowerShell 7. Supply the approved ZIP digest separately and adjust the example paths. Use a fresh output name or folder.

Запускайте [Build-Setup.ps1](Build-Setup.ps1) из корня репозитория в PowerShell 7. Подставьте в пример пути и заранее проверенный SHA-256 архива. Выберите папку, где ещё нет установщика этой версии.

```powershell
pwsh -NoProfile -File ./installer/Build-Setup.ps1 `
  -ZipPath 'C:\Release\SharedGPT-Windows-x64.zip' `
  -ZipSha256 '<64 hex characters>' -Version 1.7.2 `
  -IsccPath 'C:\Inno Setup 6\ISCC.exe' -OutDir 'C:\Release'
```

| ISCC | Input / Вход |
| --- | --- |
| `/DPayloadDir=<path>` | Absolute extraction folder / Абсолютный путь распаковки |
| `/DReleaseVersion=1.7.2` | `x.y.z` → `x.y.z.0` in the desktop EXE |
| `/DChatSha256=<hash>` | `Общий чат GPT.exe` |
| `/DBridgeSha256=<hash>` | `SharedGpt.Mcp.exe` |
| `/DConnectRuSha256=<hash>` | `Подключить Codex.cmd` |
| `/DDisconnectRuSha256=<hash>` | `Отключить Codex.cmd` |
| `/DConnectEnSha256=<hash>` | `Connect Codex.cmd` |
| `/DDisconnectEnSha256=<hash>` | `Disconnect Codex.cmd` |
| `/DGuideRuSha256=<hash>` | `Начать здесь.txt` |
| `/DGuideEnSha256=<hash>` | `Start here.txt` |
| `/O<path>` | Absolute output folder / Абсолютный путь для результата |

Pass each argument as one string, followed by `installer\SharedGPT.iss`. Keep `AppId=SharedGPT.Windows.x64` across releases. Output is `SharedGPT-Setup-x.y.z-x64.exe`. Use `/LANG=english` or `/LANG=russian` to select the wizard language.

Каждый параметр передавайте одним аргументом, даже если путь содержит пробелы. Последним укажите `installer\SharedGPT.iss`. Сохраняйте `AppId=SharedGPT.Windows.x64` между выпусками. Результат сборки — `SharedGPT-Setup-x.y.z-x64.exe`. Язык мастера можно задать параметром `/LANG=english` или `/LANG=russian`.
