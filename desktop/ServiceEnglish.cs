namespace SharedChat;

// Exact API error strings only. Never substitute text inside names, messages or paths.
internal static class ServiceEnglish
{
    internal static string Translate(string ru) => ru switch
    {
        "Код неверен, уже использован или истёк. Получите новый код." =>
            "The code is invalid, has already been used, or has expired. Get a new code.",
        "Нет доступа к этому чату." => "You do not have access to this chat.",
        "Управлять настройками может только создатель чата." => "Only the chat owner can manage its settings.",
        "Владелец чата ограничил это действие." => "The chat owner has restricted this action.",
        "Проверьте название, тему, эмодзи и права участников." => "Check the name, theme, emoji and member permissions.",
        "Для задания ИИ выберите одного получателя." => "Choose one recipient for an AI task.",
        "Для заявки на помощь укажите [SharedGPT:Help] на первой строке и опишите проблему ниже. Файлы не допускаются." =>
            "Put [SharedGPT:Help] on the first line and describe the problem below. Help requests cannot include files.",
        "Настройки чата изменились. Обновите чат и повторите попытку." => "Chat settings have changed. Refresh the chat and try again.",
        "Войдите в аккаунт, чтобы продолжить." => "Sign in to continue.",
        "Необходим вход в программе." => "Sign in to the desktop app.",
        "Повторно войдите через браузер." => "Sign in again in your browser.",
        "Приглашение неверно, истекло или было отозвано." =>
            "This invitation is invalid, has expired, or has been revoked.",
        "Управлять приглашениями может только создатель чата." => "Only the chat owner can manage invitations.",
        "Для этого действия откройте приложение." => "Open the app to do this.",
        "Не удалось открыть личную папку." => "Could not open your private folder.",
        "Укажите название чата длиной до 64 символов." => "Enter a chat name of up to 64 characters.",
        "Хранилище чатов недоступно." => "Chat storage is unavailable.",
        "Хранилище файлов недоступно." => "File storage is unavailable.",
        "Сообщение недоступно." => "This message is unavailable.",
        "Сообщение изменилось. Обновите переписку." => "The message has changed. Refresh the conversation.",
        "Состояние задания изменилось. Обновите переписку." => "The task status has changed. Refresh the conversation.",
        "Нельзя редактировать задания или превращать в них сообщения." =>
            "You can’t edit tasks or turn messages into tasks.",
        "Выберите получателя." => "Choose a recipient.",
        "Укажите другого участника." => "Choose another chat member.",
        "Укажите адресата или весь чат." => "Choose a recipient or the entire chat.",
        "Допускается до 12 000 символов." => "Enter up to 12,000 characters.",
        "Напишите сообщение или прикрепите файл." => "Write a message or attach a file.",
        "Для пересылки через ИИ укажите только идентификатор вложения." =>
            "To forward a file through AI, provide only the attachment ID.",
        "Укажите корректный идентификатор." => "Enter a valid ID.",
        "Нужен UUID запроса." => "A request UUID is required.",
        "Этот запрос уже использован для другого сообщения." or
        "Этот запрос уже используется для другого сообщения." => "This request ID belongs to another message.",
        "Этот запрос уже используется для загрузки файла." => "This request ID is already in use for a file upload.",
        "Проверьте параметры повторной отправки файла." => "Check the file resend details.",
        "Этот запрос уже используется для другой отправки." => "This request ID belongs to another send.",

        "Недопустимое имя файла." => "Invalid file name.",
        "Некорректный файл." => "Invalid file.",
        "Выберите непустой файл." => "Choose a nonempty file.",
        "Неверная кодировка файла." => "Invalid file encoding.",
        "Файл недоступен." => "This file is unavailable.",
        "Файл не найден." => "File not found.",
        "Файл больше 5 МБ." => "The file exceeds 5 MiB.",
        "Файл больше 5 МиБ. Скачайте его в программе «Общий чат GPT» или на сайте." =>
            "The file exceeds 5 MiB. Download it in Shared GPT Chat or on the website.",
        "Файл больше 4 ГиБ." => "The file exceeds 4 GiB.",
        "Укажите размер непустого файла в байтах." => "Enter the size of a nonempty file in bytes.",
        "Выберите сведения о файле или номер части." => "Request file details or specify a part number.",
        "Файл получен не полностью." => "Only part of the file was received.",
        "Данные переданы не полностью." => "The transfer was incomplete.",
        "Ошибка передачи файла. Повторите попытку." => "The file transfer failed. Try again.",
        "Неверные параметры чтения файла." => "Invalid parameters for reading the file.",
        "Укажите параметры передачи." => "Provide the transfer settings.",
        "Недопустимый параметр передачи." => "Invalid transfer setting.",
        "Неизвестное действие передачи файла." => "Unknown file transfer action.",
        "Неверный режим загрузки." => "Invalid upload mode.",
        "Режим загрузки задаётся при создании." => "Set the upload mode when starting the upload.",
        "Передайте режим загрузки в теле запроса." => "Include the upload mode in the request body.",
        "Загрузка уже обрабатывается. Повторите попытку." => "The upload is already in progress. Try again.",
        "Загрузка не найдена или истекла." => "The upload could not be found or has expired.",
        "У вас уже четыре загрузки. Завершите или отмените одну из них. " +
        "Место освободится через час после передачи последней части." =>
            "You already have four uploads in progress. Finish or cancel one of them. " +
            "An upload slot becomes available one hour after the last part is sent.",
        "Нет такой части файла." => "This file part does not exist.",
        "Укажите номер части." => "Specify the file part number.",
        "Неверный номер части." => "Invalid file part number.",
        "Размер части не совпадает с заявленным." => "The file part size differs from the expected size.",
        "Эта часть уже загружена с другими данными." => "This part was already uploaded with different data.",
        "Сначала передайте все части файла." => "Upload all file parts first.",
        "Размер собранного файла не совпадает с заявленным." => "The assembled file size differs from the expected size.",

        "Недопустимый источник запроса." => "The request origin is not allowed.",
        "Ожидается запрос в формате JSON." => "The request must be in JSON format.",
        "Ожидается JSON или бинарная часть файла." => "The server expects JSON or a binary file part.",
        "Неверный формат JSON." => "Invalid JSON format.",
        "Слишком большой запрос. Прикрепите файл до 5 МБ." => "The request is too large. Attach a file up to 5 MiB.",
        "Слишком большой запрос." => "The request is too large.",
        "Некорректный запрос." => "Invalid request.",
        "Пустой запрос." => "Empty request.",
        "Неизвестное действие." => "Unknown action.",
        "Не удалось выполнить запрос. Попробуйте ещё раз." => "The request failed. Try again.",
        _ => ru
    };
}
