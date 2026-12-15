# Подпись издателя Windows · Windows publisher signing

[Русский](#русский) · [English](#english) · 2026-12-15

## Русский

**Для разработчика из России мы не нашли бесплатного способа подписать выпуск 1.7.0 на GitHub так, чтобы Windows доверяла подписи без ручной установки сертификата.** Это касается `Общий чат GPT.exe`, `SharedGpt.Mcp.exe` и установщика `SharedGPT-Setup-1.7.0-x64.exe`. Самоподписанный сертификат потребует отдельной настройки доверия на компьютерах получателей. Даже с доверенной подписью Authenticode [SmartScreen может предупредить о новом файле][ms].

- [SignPath Foundation][sp] требует лицензию, одобренную OSI. [Условия SharedGPT](../NOTICE.md) открывают исходники для просмотра. Публикации кода на GitHub недостаточно. В бесплатной программе издателем выступает фонд.
- [Microsoft Artifact Signing][azure] предоставляет Public Trust частным разработчикам в США и Канаде. России нет и в списке стран для организаций. [Sectigo][sectigo] и [Certum][certum] опубликовали ограничения на выдачу сертификатов в России. Перед оплатой другому поставщику уточните, выдаёт ли он сертификат **Code Signing** с доверием Windows для вашего места проживания и типа заявителя.
- [Microsoft Store][ms] бесплатно подписывает прошедший проверку пакет MSIX. Для этого нужны отдельная упаковка и [регистрация издателя][store]. Доступность регистрации из России не проверялась. При подаче EXE в Store издатель сам подписывает установщик и вложенные программы.

**Подписи обновлений** подтверждают целостность выпуска. Для отображения проверенного издателя в Windows нужна отдельная подпись Authenticode.

- При полном обновлении клиент [проверяет подпись ECDSA](../desktop/Updates.cs) манифеста `SharedGPT-update.json`, затем размер и SHA-256 установщика.
- Для установленной копии пользователь может [включить пофайловое обновление](../desktop/AutoUpdate.cs). Отдельный подписанный манифест `SharedGPT-patch.json` описывает архив изменений `SharedGPT-patch.zip`. Если пакет подходит установленной версии, программа применяет изменения при штатном выходе без черновиков и активных задач. Этот режим обходится без загрузки установщика и запуска мастера.

### Когда появится доверенный сертификат

1. Для нового выпуска сначала подпишите `SharedGpt.Mcp.exe` с отметкой времени. Проверьте размер до 1 МиБ включительно. Запишите SHA-256 подписанного файла в константу `BridgeHash` файла [Connections.cs](../desktop/Connections.cs). Для переноса подключения Codex хеш старого модуля должен входить в список разрешённых, а хеш новой копии — совпадать с текущим `BridgeHash`. Владелец проверяет пути и подтверждает перенос.
2. Пересоберите и подпишите `Общий чат GPT.exe`. Для всех подписей используйте SHA-256 и отметку времени RFC 3161. Соберите ZIP из восьми файлов и передайте его SHA-256 в [Build-Setup.ps1](../installer/Build-Setup.ps1). Для подписи установщика и программы удаления настройте [SignTool в Inno Setup][inno] при сборке.
3. Проверьте издателя и отметку времени каждого EXE командой [SignTool][tool] ниже. Протестируйте установку, переход с прежней версии и подключение Codex. [Подпишите манифест полного обновления](../installer/Releasing.md) с окончательным размером и SHA-256 установщика.
4. После подписания изменённых EXE соберите ZIP изменений из окончательных файлов и подпишите отдельный манифест пофайлового обновления. Обновите `SHA256SUMS.txt`. Сохраняйте опубликованные файлы прежних выпусков без изменений.

## English

**We found no verified free way for a developer based in Russia to sign the SharedGPT 1.7.0 GitHub release with public Windows trust.** This covers `Общий чат GPT.exe`, `SharedGpt.Mcp.exe` and `SharedGPT-Setup-1.7.0-x64.exe`. A self-signed certificate requires separate trust configuration on recipients’ PCs. [SmartScreen can still warn about a new file][ms] with a trusted Authenticode signature.

- [SignPath Foundation][sp] requires an OSI-approved license. [SharedGPT’s terms](../NOTICE.md) permit source inspection. Publishing the code on GitHub alone does not qualify. The foundation appears as the publisher under its free program.
- [Microsoft Artifact Signing][azure] limits Public Trust for individuals to the US and Canada. Russia is also absent from its organization list. [Sectigo][sectigo] and [Certum][certum] publish restrictions on issuance in Russia. Before paying another provider, confirm it can issue a **Code Signing** certificate trusted by Windows for your location and applicant type.
- [Microsoft Store][ms] signs a certified MSIX package for free. This requires separate packaging and [publisher registration][store]. We have not verified registration from Russia. For an EXE submission, the publisher signs the installer and the programs it contains.

**Update signatures** protect release integrity. Windows needs a separate Authenticode signature to identify a verified publisher.

- For a full update, the client [verifies the ECDSA signature](../desktop/Updates.cs) on `SharedGPT-update.json`, then checks the installer’s size and SHA-256.
- Users of an installed copy can [opt into file updates](../desktop/AutoUpdate.cs). A separate signed manifest, `SharedGPT-patch.json`, describes the changes in `SharedGPT-patch.zip`. If the package matches the installed version, the app applies it on a normal exit with no drafts or active tasks. This mode never downloads or runs the installer.

### Once a trusted certificate is available

1. For a new release, sign and timestamp `SharedGpt.Mcp.exe` first. Check that the signed file is at most 1 MiB. Set `BridgeHash` in [Connections.cs](../desktop/Connections.cs) to its SHA-256. Moving the Codex connection requires an approved hash for the previous module and the exact current `BridgeHash` for the new copy. The owner checks both paths and confirms the move.
2. Rebuild and sign `Общий чат GPT.exe`. Use SHA-256 and an RFC 3161 timestamp for all code signatures. Package the eight files into the ZIP and pass its SHA-256 to [Build-Setup.ps1](../installer/Build-Setup.ps1). Configure [Inno Setup’s SignTool][inno] to sign the installer and uninstaller during the build.
3. Check each EXE’s publisher and timestamp with [SignTool][tool] below. Test installation, upgrade and the Codex connection. [Sign the full update manifest](../installer/Releasing.md) using the final installer size and SHA-256.
4. After signing all changed EXEs, build the ZIP of changes from the final files and sign the separate file update manifest. Regenerate `SHA256SUMS.txt`. Leave previously published files unchanged.

### Проверка · Verification

```powershell
signtool verify /pa /all /tw /v "Общий чат GPT.exe"
signtool verify /pa /all /tw /v "SharedGpt.Mcp.exe"
signtool verify /pa /all /tw /v "SharedGPT-Setup-1.7.0-x64.exe"
```

[ms]: https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options
[store]: https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account?tabs=individual
[azure]: https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart
[sp]: https://signpath.org/terms
[sectigo]: https://www.sectigo.com/knowledge-base/detail/Banned-Country-List-1527076085907
[certum]: https://www.certum.eu/en/news/change-in-the-rules-of-providing-trust-services-and-their-sale-on-the-territory-of-the-russian-federation-and-the-republic-of-belarus/
[tool]: https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool
[inno]: https://jrsoftware.org/ishelp/topic_setup_signtool.htm
