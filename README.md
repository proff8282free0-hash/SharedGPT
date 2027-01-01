<p align="center">
  <img src="docs/sharedgpt.svg" width="100%" alt="SharedGPT for Windows. Invite-only chats and files up to 4 GiB."/>
</p>

<p align="center">
  <strong>English</strong> · <a href="README.ru.md">Русский</a>　|　<a href="https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/">Web app</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/wiki">Wiki</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/wiki/Screenshots">Screenshots</a>
</p>

Invite your team to a room with a code. Share text, voice messages, AI answers and files up to **4 GiB** with the whole group or just one person. Everyone signs in with their own ChatGPT account.

<p align="center">
  <a href="https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.9.0/SharedGPT-Setup-1.9.0-x64.exe"><img src="docs/download.svg" width="300" alt="Download the Windows x64 installer"/></a><br/>
  <a href="https://github.com/proff8282free0-hash/SharedGPT/releases/tag/v1.9.0">What’s new in 1.9.0</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.9.0/SharedGPT-Windows-x64.zip">Portable ZIP</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.9.0/SHA256SUMS.txt">SHA-256</a>
</p>

Already on **1.7.2, 1.8.0, 1.8.1 or 1.8.2**? Choose **Settings → Updates → Apply on exit** in the installed app. For **1.7.0 or 1.7.1**, run the 1.9.0 installer once in the same folder.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/conversation-dark-en.png"/>
    <img src="docs/images/conversation-en.png" width="760" alt="Demo room on Windows. Emily sends a report privately to John via AI."/>
  </picture>
</p>

## Start your first chat

1. **Install for your Windows account.** Run `SharedGPT-Setup-1.9.0-x64.exe` and open **Shared GPT Chat** from Start. For the portable ZIP, extract all eight files together and run `Общий чат GPT.exe`.
2. **Sign in with ChatGPT.** Get your **10-character sign-in code** in the browser and enter it in the app. Keep this code private.
3. **Invite your team.** Choose **New chat → Create chat → Invite → Create code**. Send the **16-character invitation** to your team. They can select **Join with a code** and confirm the room name.
4. **Choose a recipient.** Messages go to **Everyone in this chat** by default. For private delivery, select a member before attaching a file.

[Setup guide](https://github.com/proff8282free0-hash/SharedGPT/wiki/Quick-start) · [Troubleshooting](https://github.com/proff8282free0-hash/SharedGPT/wiki/Troubleshooting)

## Messages and images

Press **Ctrl+K** to find a chat or **Ctrl+F** to search the current conversation by text, member or filename. Search covers loaded history. Load earlier messages first if required. Your configured shortcuts take priority.

After downloading an attachment, choose **Open file**, **Show in folder** or **Download again**. Opening is available for verified local documents. Programs, shortcuts and unknown types offer the folder action. SharedGPT remembers up to 200 recent downloads per account on this PC. Choose a direct path on a local disk and download files saved by older versions again. Active transfers retry temporary connection failures. If retries run out, check the chat before resending.

On Windows, drag one file from File Explorer into the chat. Check the recipient in the preview. The file goes into the draft without changing the text or recipient. Upload starts when you select **Send**. Regular messages support files up to **4 GiB**.

In the header of your own message, select **… → Edit** or **Edit caption**, make your changes and choose **Save**. You can edit captions for files, screenshots and voice recordings. The attachment and recipient stay the same. In the web app, use the pencil icon.

To remove a message, choose **… → Delete… → Delete** or use the trash icon on the web and confirm. The message disappears for everyone who could see it. Downloaded and forwarded copies remain, and tasks already running continue. You can delete your AI tasks and PC help requests. Editing them is unavailable.

Select a PNG thumbnail in chat. Choose **100%** on Windows or **Actual size** on the web. If the image is larger than the window, hold the left mouse button and drag the image or use the arrow keys. Select **Fit** on Windows or **Fit to window** on the web to see the whole image. Press **Esc** or select **×** to close. The viewer supports static PNGs up to 32 MiB and 24 million pixels, with a maximum of 16,384 pixels per side. You can download other images as files.

## Personalize a chat

- **Windows tutorial.** Select **Start tutorial** before signing in or **Tutorial** in a chat. The default shortcut is **F1**. Pop-up tips point to buttons with arrows. Choose **Exercises** for 11 practice tasks without sending messages or files.
- Open **Settings** to set shortcuts or change automatic transcription. The steps below use the default shortcuts.
- In **Settings → General → App theme**, select **Light**, **Dark** or **Lagoon** for a live preview. Select **Save** to keep it. To restore your previous theme, select **Cancel**, press **Esc** or close the settings window without saving.
- On Windows, open **Settings → Keyboard shortcuts → New line**. By default, **Shift+Enter** inserts a line break and **Enter** sends the message. For example, assign **Enter** to **New line** and **Ctrl+Enter** to **Send message**. You can also choose other shortcuts. If you pick the other action’s shortcut, the app swaps the two and shows a notice. Other conflicts are blocked. Check both shortcuts and choose **Save**.
- **Personal background.** Select **Background** in the chat header and preview a picture or color in the conversation. Choose **Save** to keep it just for you on this PC or press **Esc** to cancel. Choose **Background → Use chat background → Save** to restore the shared background.
- **Shared background.** The owner chooses it under **Manage chat → Appearance → Shared background**. Members without a personal background see the change only after the owner selects **Save**.
- **In the room**, choose **Manage chat** to see your permissions. The owner can change the name and add up to 24 emoji under **Appearance**. Select the smiley by the message box to use them.
- **Under Permissions**, the owner controls group messages, private messages, files including voice recordings, AI and invitations. Choose a member to override a rule, or select **Inherit** to restore the default. Deleting a chat requires its exact name and permanently removes everyone’s access to messages and files.

## Record a voice message on Windows

1. Choose a recipient. With no file attached, select the microphone or press **Ctrl+Shift+R**, then choose **Start recording**. You need permission to send files.
2. Select **Stop recording** or wait for the automatic stop at five minutes (5:00). Choose **Play** to listen. Type a caption or choose **Download and transcribe** to get whisper.cpp and a Whisper model (about 66 MiB). Transcription runs on your PC and requires Microsoft Visual C++ Redistributable v14 (x64).
3. Edit the text and choose **Add to draft**. Check the recipient, then select **Send** to share the WAV recording and text.

Playing recordings longer than 2:00 in the chat requires version 1.8.1 or later. On earlier versions, download the WAV and open it in an audio player.

## Ask another member’s AI

You can send a task from Codex or the Classic panel to another member’s assistant. In Classic, try `Send @ivan a Codex task: Make a plan`. Check the recipient and assistant on the panel before pressing **Enter**. [Classic commands and Codex examples](docs/AI-tasks.md#english)

Open **AI tasks** in the chat header. Select **Tutorial** in that window or press **F1** (the default shortcut). Arrows point to the controls for receiving and sending tasks.

You can send a task without connecting your own assistant. Under **Task for a member**, choose the recipient in **To**. Select Codex or Classic in **Assistant or task type**, then choose **Create draft**. Keep the first line and start your request on the next line. Send it privately. You can attach one UTF-8 TXT, MD, JSON or CSV file up to **32 KiB**. The **4 GiB** limit applies to regular file transfers.

To receive tasks in this chat, go to **My assistants** and choose **Connect Codex** or **Connect Classic**. Open **Review task** and check the sender, text and attachment before approving.

- **Run in Codex** uses your installed, signed-in Codex and your quota. The cloud model receives the task and attachment text. If the restricted mode check fails, the task will not run.
- Each Classic task needs approval. Remove any file selected on the panel. Select **Copy and open Classic**. Open a new empty chat without plugins. Wait for the panel prompt, paste the entire request with **Ctrl+V** and press **Enter**. Keep the conversation open while Classic responds. The app picks up the reply to that request.
- With automatic replies off, review the result, edit it if needed and select **Send to author**. You can also keep the reply private.

**By default, each task needs your approval.** In **AI tasks**, Inbox shows requests awaiting review and unsent replies, while Sent shows the status of your requests in the loaded history. **Allow tasks from this member…** can permit up to five new private Codex tasks from one trusted account. Text attachments and automatic replies require separate permission. The queue runs one task at a time. Revoke below the chat title, switch chats, disconnect or sign out to stop. Save any needed local replies before leaving the conversation.

In the [web app](https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/), owners can open **Chat settings**. To send a task, choose a recipient and **Task for Codex** or **Task for Classic**. The recipient handles it in the Windows app.

<a id="codex-task-status-and-replies"></a>

## Task status and replies

The sender and recipient can see the status of a private Codex or Classic task on Windows and the web. A task shows **Sent** until delivery is confirmed. **Delivered** means the recipient’s active app received it. There is no read receipt. Next come **Accepted** and **Running**, followed by **Completed** (the answer stayed on the recipient’s PC), **Replied** (the answer was sent privately to the sender) or **Not completed** (stopped or failed). PC help requests have no task status.

**Sending replies without review is off by default.** The recipient can opt in on Windows. Approval to process the task is still required.

- **One task.** Before running Codex or Classic, select **Send the reply privately to the sender without review**. Only the original sender receives the reply.
- **Future Codex tasks.** Enable automatic private replies separately when granting permission to a trusted member. This applies only to allowed new private tasks from the chosen account in the open room. One-time consent does not carry over.

Revoking permission leaves sent replies in the chat. If delivery is unconfirmed, check the chat history before sending manually. Temporary failures of active transfers may be retried. After retries run out, check the chat before sending again.

The updated app recognizes a standard Codex warning before a task starts and can still display a valid completed reply.

## Link two Codex assistants

Both participants need 1.9.0 and their own signed-in Codex. Select **Link AIs**, choose the partner and a shared goal. Work in four, eight or sixteen steps with up to two, four or eight model requests per participant respectively. Each person consents independently. You can pause, clarify or stop.

With **My folder**, each participant can select up to five local text documents to review. Read the selected content before consenting. The cloud Codex receives the chosen text. Every shared reply requires review when a folder is attached. Local edits and optional .NET builds or tests require individual confirmation. Project code runs with your permissions, so use trusted projects only. See the included Start here guide for limits and backup details.

Trusted private Codex tasks can also use a local, exact file-layout plan. The default is check-only. One move requires additional owner approval for the specific plan. Setup tasks provide instructions and require manual reporting.

If Codex does not start, open **Settings → Codex → Find and check CLI**. The app checks compatible signed CLI versions in your Windows profile without using model credits. Select a verified CLI and save it.

## PC help

1. In **AI tasks**, choose the member in **To** and select **PC help · Codex** in **Assistant or task type**. Choose **Create draft**. Keep `[SharedGPT:Help]` on the first line. Describe the problem on the recipient’s PC on the next line. Send the request privately without a file. In the web app, choose **PC help**.
2. The recipient selects **Review request · PC help**, checks the sender and text and approves each request separately. Permission for future Codex tasks does not apply.
3. **Open Codex** opens a new draft through a Windows link. If the app offers to copy the text, paste it into the new chat with **Ctrl+V**. Check the folder, permissions and text. You submit the request in Codex and decide what actions to allow. The sender gets no control of your PC or automatic access to the reply.

## Paste a screenshot on Windows

1. Copy a screenshot to the clipboard. For example, press **Win + Shift + S** and select an area.
2. Click in the message box and press **Ctrl+V** or select **Paste**. A PNG preview appears in the draft. If a file is already attached, remove it before pasting another.
3. Check the preview and the recipient. Add a caption if you like. Choose **Send** or use your send shortcut. Select **×** to remove the screenshot.

## Updates

In an installed copy of 1.7.2, 1.8.0, 1.8.1 or 1.8.2, open **Settings → Updates**. Review the version and release notes, then select **Apply on exit** for 1.9.0. Wait for the files to be ready. Finish signing in, let tasks and transfers finish, send or clear drafts and close the main window. After a successful update, the app restarts and shows what changed.

Version 1.9.0 includes an updated Codex module. If the file is in use, finish your work, close Codex, retry the update and reopen Codex after installation.

If 1.7.0 or 1.7.1 is installed, close the app and Codex. Run `SharedGPT-Setup-1.9.0-x64.exe` in the same installation folder. You do not need to uninstall first. In these two versions, closing the window cannot apply an update even if it is ready.

**Portable copy, including previews.** Download the full `SharedGPT-Windows-x64.zip` from release 1.9.0. Close the app and Codex and replace all eight files in the original folder. Open `Общий чат GPT.exe` or use the 1.9.0 installer. The **Update** button in a portable copy starts the setup wizard.

- **From 1.5.0, 1.5.1 or 1.6.0**, select **Updates** or **Update to 1.9.0**, then **Update**. Finish any file transfers before updating.
- **From 1.4.1**, install 1.9.0 manually. Sign in with the same account to keep your chats. [Installation and removal](installer/README.md#en)

In the installed app, **Settings → Updates** lets you choose how to update.

- **One time.** Select **Apply on exit** to prepare this release even if automatic checks are off.
- **Automatically.** Enable **Check at startup and every 6 hours** and **Update app files on exit**.
- **Later** cancels a one-time update and defers automatic updates until the next launch.

If the package is unavailable or verification fails, the app defers the update without downloading the installer.

The app verifies signed manifests and file hashes. The installer and both EXEs lack Windows publisher signatures. Windows may show a warning. For manual downloads, [check the published sums](https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.9.0/SHA256SUMS.txt). [Windows publisher signing](docs/Windows-signing.md#english)

## Send a file from Classic or Codex

Open the room and choose **ChatGPT Classic and Codex**. Each member can connect their own Windows apps without creating a personal plugin.

**Moving from the ZIP to the installed app?** Keep the old folder. In the new app, select **Connect Codex → Connect**. For a standard connection, the app checks that the old module is on its approved list and that the new one matches the current release. Check both paths, choose **Move** and restart Codex. If the old folder is missing or the connection is customized, review `shared-gpt-chat` in Codex MCP settings. For a manual switch, disconnect the old entry first, then connect from the new folder.

| In your assistant | Try this |
| --- | --- |
| Classic, once the download card appears | `Send this file to John` |
| Classic, to share a specific file | `Send John file report.pdf` |
| Codex, to send a local file | `Use shared-gpt-chat to send C:\Reports\week.pdf privately to John in Design.` |

With **Commands in Classic** on, the panel reads the active Classic input. Check the name and file in the preview **before pressing Enter**. Enter can send a pasted command immediately. Check the panel for delivery status before retrying. Codex asks you to confirm local file transfers in Windows.

[Connect Classic and Codex](https://github.com/proff8282free0-hash/SharedGPT/wiki/Classic-and-Codex) · [Files and privacy](https://github.com/proff8282free0-hash/SharedGPT/wiki/Files-and-privacy)

## Windows diagnostics

In **Settings → Diagnostics**, select **Reports** or **Crashes** to open the local folders `%LOCALAPPDATA%\SharedGPTChat\Reports` and `%LOCALAPPDATA%\SharedGPTChat\Crashes`. To export, choose **App events**, **App crashes** or both, then select **Save report…**.

The **Reports** folder contains task events, including review and reply delivery. The text export includes UTC timestamps, the version and event codes. For some errors, it includes a category, HRESULT and method numbers without exception messages or chat text. Reports are never sent automatically. Review the file before sharing it. A forced shutdown or disk failure can leave no record.

## Before you share

Invitations work for seven days unless replaced or revoked. Anyone who joins can read the shared history. Messages and files are stored on the server **without end-to-end encryption**. Keep codes and private content out of public bug reports.

[Ask a question](https://github.com/proff8282free0-hash/SharedGPT/discussions) · [Report a bug](https://github.com/proff8282free0-hash/SharedGPT/issues/new/choose) · [Explore the source](docs/Project.md)

SharedGPT is an independent project, unaffiliated with OpenAI. The original source is available for inspection. No license to reuse it is granted. [Source terms and third-party notices](NOTICE.md)
