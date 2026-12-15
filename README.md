<p align="center">
  <img src="docs/sharedgpt.svg" width="100%" alt="SharedGPT for Windows. Invite-only chats and files up to 4 GiB."/>
</p>

<p align="center">
  <strong>English</strong> · <a href="README.ru.md">Русский</a>　|　<a href="https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/">Web app</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/wiki">Wiki</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/wiki/Screenshots">Screenshots</a>
</p>

Invite your team to a room with a code. Share text, voice messages, AI answers and files up to **4 GiB** with the whole group or just one person. Everyone signs in with their own ChatGPT account.

<p align="center">
  <a href="https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.6.0/SharedGPT-Setup-1.6.0-x64.exe"><img src="docs/download.svg" width="300" alt="Download the Windows x64 installer"/></a><br/>
  <a href="https://github.com/proff8282free0-hash/SharedGPT/releases/tag/v1.6.0">What’s new in 1.6.0</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.6.0/SharedGPT-Windows-x64.zip">Portable ZIP</a>　·　<a href="https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.6.0/SHA256SUMS.txt">SHA-256</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/conversation-dark-en.png"/>
    <img src="docs/images/conversation-en.png" width="760" alt="Demo room on Windows. Emily sends a report privately to John via AI."/>
  </picture>
</p>

## Start your first chat

1. **Install for your Windows account.** Run `SharedGPT-Setup-1.6.0-x64.exe` and open **Shared GPT Chat** from Start. For the portable ZIP, extract all eight files together and run `Общий чат GPT.exe`.
2. **Sign in with ChatGPT.** Get your **10-character sign-in code** in the browser and enter it in the app. Keep this code private.
3. **Invite your team.** Choose **New chat → Create chat → Invite → Create code**. Send the **16-character invitation** to your team. They can select **Join with a code** and confirm the room name.
4. **Choose a recipient.** Messages go to **Everyone in this chat** by default. For private delivery, select a member before attaching a file.

[Setup guide](https://github.com/proff8282free0-hash/SharedGPT/wiki/Quick-start) · [Troubleshooting](https://github.com/proff8282free0-hash/SharedGPT/wiki/Troubleshooting)

## Personalize a chat

- **On your PC**, select **Start tutorial** before signing in, or press **F1** for 11 practice exercises. No messages or files are sent. Open **Settings** to choose Light, Dark or Lagoon, set shortcuts or change automatic transcription. The steps below use the default shortcuts.
- **In the room**, choose **Manage chat** to see your permissions. The owner can change the name and background and add up to 24 emoji under **Appearance**. Select the smiley by the message box to use them.
- **Under Permissions**, the owner controls group messages, private messages, files including voice recordings, AI and invitations. Choose a member to override a rule, or select **Inherit** to restore the default. Deleting a chat requires its exact name and permanently removes everyone’s access to messages and files.

## Record a voice message on Windows

1. Choose a recipient. With no file attached, select the microphone or press **Ctrl+Shift+R**, then choose **Start recording**. You need permission to send files.
2. Select **Stop recording** within two minutes or wait for the automatic stop. Choose **Play** to listen. Type a caption or choose **Download and transcribe** to get whisper.cpp and a Whisper model (about 66 MiB). Transcription runs on your PC and requires Microsoft Visual C++ Redistributable v14 (x64).
3. Edit the text and choose **Add to draft**. Check the recipient, then select **Send** to share the WAV recording and text.

## Ask another member’s AI

In **AI tasks**, choose a member and their Codex or Classic, then **Create draft**. Keep the first line and start your request on the next line. Send it privately. You can attach one UTF-8 TXT, MD, JSON or CSV file up to **32 KiB**. The **4 GiB** limit applies to regular file transfers.

To handle incoming tasks, connect the app under **AI tasks** in the current room. Open **Review task** and check the sender, text and attachment before approving.

- **Run in Codex** uses your installed, signed-in Codex and your quota. The cloud model receives the task and attachment text. If the restricted mode check fails, the task will not run.
- **Copy and open Classic** pauses automatic commands. Paste the request into a new Classic chat, review it and send it yourself. Paste the answer back into **Classic reply**.
- Select **Private draft**, check the reply and the original sender, then choose **Send**.

**By default, each task needs your approval.** For a Codex task without a file, **Allow future tasks…** lets one member, including their AI, start up to five new private text tasks without further confirmation. Only allow someone you trust. Tasks run one at a time with no queue. Find results in **AI tasks**. **Revoke** below the chat title stops processing and clears the results. Switching chats or disconnecting resets permission.

In the [web app](https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/), owners can open **Chat settings**. To send a task, choose a recipient and **Task for Codex** or **Task for Classic**. The recipient handles it in the Windows app.

## Paste a screenshot on Windows

1. Copy a screenshot to the clipboard. For example, press **Win + Shift + S** and select an area.
2. Click in the message box and press **Ctrl+V** or select **Paste**. A PNG preview appears in the draft. If a file is already attached, remove it before pasting another.
3. Check the preview and the recipient. Add a caption if you like. Press **Enter** to send, or select **×** to remove the screenshot.

## Updates

- **From 1.5.0 or 1.5.1**, select **Updates** or **Update to 1.6.0**, then **Update**. Finish any file transfers before updating.
- **From 1.4.1**, install 1.6.0 manually. Sign in with the same account to keep your chats. [Installation and removal](installer/README.md#en)

Select **Updates · 1.6.0** on the sign-in screen or in the sidebar to see the current version and release notes. When a new stable release is available, review the changes and choose **Update** or **Later**. **Update** opens the installer. To stay portable, download the new ZIP manually.

The app verifies signed update information and checks the installer’s SHA-256. The installer and both EXEs lack Windows publisher signatures. Windows may show a warning. For manual downloads, [check the published sums](https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.6.0/SHA256SUMS.txt).

## Send a file from Classic or Codex

Open the room and choose **ChatGPT Classic and Codex**. Each member can connect their own Windows apps without creating a personal plugin.

**Moving from the ZIP to the installed app?** Keep the old folder. In the new app, select **Connect Codex → Connect**. For a standard connection with an identical, verified module in both folders, the app offers to move the connection. Check both paths, choose **Move** and restart Codex. If the old folder is missing or the connection is customized, review `shared-gpt-chat` in Codex MCP settings. For a manual switch, disconnect the old entry first, then connect from the new folder.

| In your assistant | Try this |
| --- | --- |
| Classic, once the download card appears | `Send this file to John` |
| Classic, to share a specific file | `Send John file report.pdf` |
| Codex, to send a local file | `Use shared-gpt-chat to send C:\Reports\week.pdf privately to John in Design.` |

With **Commands in Classic** on, the panel reads the active Classic input. Check the name and file in the preview **before pressing Enter**. Enter can send a pasted command immediately. Check the panel for delivery status before retrying. Codex asks you to confirm local file transfers in Windows.

[Connect Classic and Codex](https://github.com/proff8282free0-hash/SharedGPT/wiki/Classic-and-Codex) · [Files and privacy](https://github.com/proff8282free0-hash/SharedGPT/wiki/Files-and-privacy)

## Before you share

Invitations work for seven days unless replaced or revoked. Anyone who joins can read the shared history. Messages and files are stored on the server **without end-to-end encryption**. Keep codes and private content out of public bug reports.

[Ask a question](https://github.com/proff8282free0-hash/SharedGPT/discussions) · [Report a bug](https://github.com/proff8282free0-hash/SharedGPT/issues/new/choose) · [Explore the source](docs/Project.md)

SharedGPT is an independent project, unaffiliated with OpenAI. The original source is available for inspection. No license to reuse it is granted. [Source terms and third-party notices](NOTICE.md)
