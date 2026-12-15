# Publishing a Windows update · Выпуск обновления

[Setup build instructions · Сборка установщика](README.md#build) · [Windows publisher signing · Подпись издателя](../docs/Windows-signing.md)

## Для владельца выпуска

1. Увеличьте версию `x.y.z` в [SharedChat.csproj](../desktop/SharedChat.csproj). Обновите `CurrentNotes` в [UpdateUi.cs](../desktop/UpdateUi.cs) на двух языках, инструкции ZIP, ссылки и описание релиза. Если модуль Codex изменился, укажите SHA-256 окончательной копии в `BridgeHash` в [Connections.cs](../desktop/Connections.cs) до сборки клиента. Проверьте перенос старого модуля с разрешённым хешем и подтверждение владельца.
2. Соберите полный ZIP из восьми файлов и установщик той же версии в новой папке. Проверьте чистую установку, переход с прежней версии, повторную установку и удаление. Зафиксируйте SHA-256 итоговых ZIP и установщика.
3. Соберите архив изменений [Build-Patch.py](Build-Patch.py) из окончательного ZIP 1.7.2 и двух полных ZIP версий 1.7.0 и 1.7.1. Для каждой базы укажите отдельную пару `--base ZIP SHA256`. В обеих старых версиях помощник обновления при выходе завершается до замены файлов. Владелец выпуска может использовать этот пакет для разового восстановления через отдельно проверенный исправленный помощник. Пользователям установленной 1.7.0 или 1.7.1 нужен мастер 1.7.2 поверх прежней версии. Для переносимой копии нужен полный ZIP.
4. На изолированных копиях проверьте результат для каждой базы по восьми файлам целевого ZIP, отказ при изменённых файлах и откат при ошибке. Зафиксируйте SHA-256 архива изменений. Подпишите оба манифеста командами ниже из профиля Windows владельца. Сверьте обе подписи и выбор пакета клиентом. В установленной 1.7.2 проверьте разовое и автоматическое обновление с согласия пользователя на совместимом тестовом пакете. Закройте главное окно обычным способом и убедитесь, что приложение перезапустилось и показало изменения. Манифесты не заменяют Authenticode.
5. Сформируйте `SHA256SUMS.txt` по пяти окончательным файлам. Привяжите тег `vX.Y.Z` к проверенному коммиту. Загрузите шесть файлов в выпуск GitHub, сверьте хеши и опубликуйте стабильный выпуск как **Latest**. Проверьте загрузку с предыдущего клиента и отсутствие предложения обновиться на той же версии. Не заменяйте опубликованные файлы.
6. Храните профиль Windows и защищённый DPAPI ключ отдельно от исходников и файлов выпуска. Оба сценария сверяют ключ с открытым ключом программы. При потере ключа потребуется ручная установка версии с новым открытым ключом.

## For the release owner

1. Bump `x.y.z` in [SharedChat.csproj](../desktop/SharedChat.csproj). Update both languages in `CurrentNotes` in [UpdateUi.cs](../desktop/UpdateUi.cs), the ZIP guides, download links and release notes. If the Codex module changed, set `BridgeHash` in [Connections.cs](../desktop/Connections.cs) to its final SHA-256 before building the app. Check moving an approved previous module with owner confirmation.
2. Build the full eight-file ZIP and matching installer in a fresh directory. Test clean installation, upgrade, reinstall and removal. Record the final ZIP and installer digests.
3. Use [Build-Patch.py](Build-Patch.py) with the final 1.7.2 ZIP and both full baseline ZIPs from 1.7.0 and 1.7.1. Supply a separate `--base ZIP SHA256` pair for each. The update helper in both older releases exits before replacing files. The release owner can use this package for a one-time repair with a separately verified copy of the corrected helper. Users with an installed copy of 1.7.0 or 1.7.1 should run the 1.7.2 wizard over the existing installation. Portable users need the full ZIP.
4. In isolated copies, compare the result for each baseline with all eight target ZIP entries. Test refusal on changed input and rollback on failure. Record the approved patch ZIP digest. Sign both manifests in the release owner’s Windows profile. Verify both signatures and package selection. In an installed 1.7.2 copy, test one-time and automatic updates with user consent and a compatible test package. Close the main window normally and verify that the app restarts and shows the release notes. Windows Authenticode signing is separate.
5. Generate `SHA256SUMS.txt` from the five final assets. Tag the reviewed commit `vX.Y.Z`. Attach all six files to the GitHub release. Compare uploaded hashes and publish a stable release as **Latest**. Verify that an older client can download it and that the current version ignores it. Keep published files unchanged.
6. Keep the Windows profile and DPAPI-protected signing key outside the repository and release assets. Both scripts check the key against the client’s public key. If the signing key is lost, users must install a new version manually to trust a replacement key.

## Python 3.10+ · PowerShell 7.2+ · Windows

Запускайте из корня репозитория. Подставьте свои пути и заранее проверенные SHA-256 архивов. После создания архива изменений проверьте его и только потом подписывайте манифесты. Списки изменений сохраните в UTF-8.

Run from the repository root. Replace the example paths and use independently verified archive digests. Check the patch archive before signing the manifests. Save the short release notes in UTF-8.

```powershell
python ./installer/Build-Patch.py `
  --version 1.7.2 `
  --target 'C:\Release\SharedGPT-Windows-x64.zip' '<approved 1.7.2 ZIP SHA-256>' `
  --base 'C:\Old\1.7.0\SharedGPT-Windows-x64.zip' '<approved 1.7.0 ZIP SHA-256>' `
  --base 'C:\Old\1.7.1\SharedGPT-Windows-x64.zip' '<approved 1.7.1 ZIP SHA-256>' `
  --out-dir 'C:\Release'
```

[Full update · Полное обновление](New-ReleaseManifest.ps1) · [File update · Пофайловое обновление](New-PatchManifest.ps1)

```powershell
./installer/New-ReleaseManifest.ps1 `
  -Installer 'C:\Release\SharedGPT-Setup-1.7.2-x64.exe' `
  -ExpectedSha256 '<approved installer SHA-256>' `
  -NotesRu (Get-Content 'C:\Notes\ru.txt' -Raw -Encoding utf8).Trim() `
  -NotesEn (Get-Content 'C:\Notes\en.txt' -Raw -Encoding utf8).Trim()

./installer/New-PatchManifest.ps1 `
  -Patch 'C:\Release\SharedGPT-patch.zip' `
  -ExpectedSha256 '<approved patch ZIP SHA-256>'
```

## Release assets · Файлы релиза

- `SharedGPT-Setup-X.Y.Z-x64.exe`
- `SharedGPT-Windows-x64.zip`
- `SharedGPT-update.json`
- `SharedGPT-patch.zip`
- `SharedGPT-patch.json`
- `SHA256SUMS.txt` — SHA-256 of the five files above / SHA-256 пяти файлов выше

The client checks `releases/latest/download/SharedGPT-update.json`, then retrieves the patch manifest and ZIP from the matching release tag for a file update. Changes on `main` alone do not trigger updates.

Программа проверяет манифест последнего стабильного выпуска. Для пофайлового обновления она загружает отдельный манифест и архив изменений по тегу этой версии. Изменения в `main` сами по себе обновление не запускают.
