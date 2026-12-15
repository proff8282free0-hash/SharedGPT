# Publishing a Windows update · Выпуск обновления

[Setup build instructions · Сборка установщика](README.md#build)

## Для владельца выпуска

1. Увеличьте версию `x.y.z` в [SharedChat.csproj](../desktop/SharedChat.csproj). Обновите `CurrentNotes` в [UpdateUi.cs](../desktop/UpdateUi.cs), обе инструкции в ZIP, ссылки и описание релиза. Если изменился модуль Codex, проверьте его новый хеш в клиенте и сборке установщика.
2. Соберите и проверьте восьмифайловый ZIP и установщик для той же версии. Используйте отдельную папку для каждой сборки. Проверьте чистую установку, обновление предыдущей версии, повторную установку и удаление. Зафиксируйте SHA-256 проверенного установщика.
3. Подпишите манифест из профиля Windows владельца выпуска командой ниже. Подставьте принятый хеш и пути к двум коротким описаниям в UTF-8. Сценарий проверяет соответствие закрытого ключа открытому ключу приложения. Подпись манифеста не заменяет Authenticode для Windows.
4. Создайте стабильный выпуск GitHub с тегом `vX.Y.Z` на проверенном коммите. Добавьте все четыре файла из списка ниже, сверьте хеши и опубликуйте как **Latest**. Проверьте загрузку с предыдущей версией клиента и отсутствие предложения обновиться на той же версии.
5. Сохраните профиль Windows и защищённый DPAPI ключ отдельно от исходников и файлов выпуска. Без исходного ключа уже установленные программы отклонят подпись следующего выпуска. При потере ключа потребуется ручная установка версии с новым открытым ключом.

## For the release owner

1. Bump `x.y.z` in [SharedChat.csproj](../desktop/SharedChat.csproj). Update both languages in `CurrentNotes` in [UpdateUi.cs](../desktop/UpdateUi.cs), the ZIP guides, download links and release notes. Check the bridge hash in the client and setup build if Codex binaries changed.
2. Build the eight-file ZIP and matching setup in a fresh directory. Test clean installation, upgrade, reinstall and removal. Record the approved installer SHA-256.
3. Run the command below in the signing owner's Windows profile. Supply the approved digest and short UTF-8 change lists. The script checks the key against the public key in the app. Manifest signing is separate from Windows Authenticode.
4. Tag the reviewed commit `vX.Y.Z`. Attach the four files below to a stable GitHub release. Compare the uploaded hashes and publish as **Latest**. Verify that an older update-capable client can download it and that the current version ignores it.
5. Keep the Windows profile and its DPAPI-protected signing key outside the repository and release assets. Losing access to this key requires a manual installation to establish trust in a new key.

## PowerShell 7.2+ · Windows

```powershell
./installer/New-ReleaseManifest.ps1 `
  -Installer 'C:\Release\SharedGPT-Setup-1.5.0-x64.exe' `
  -ExpectedSha256 '<approved installer SHA-256>' `
  -NotesRu (Get-Content 'C:\Notes\ru.txt' -Raw -Encoding utf8).Trim() `
  -NotesEn (Get-Content 'C:\Notes\en.txt' -Raw -Encoding utf8).Trim()
```

## Release assets · Файлы релиза

- `SharedGPT-Setup-X.Y.Z-x64.exe`
- `SharedGPT-Windows-x64.zip`
- `SharedGPT-update.json`
- `SHA256SUMS.txt` — SHA-256 of the three files above / SHA-256 трёх файлов выше

The client checks `releases/latest/download/SharedGPT-update.json`. Changes on `main` alone do not trigger updates.

Программа читает манифест последнего стабильного выпуска. Изменения в `main` сами по себе обновление не запускают.
