<p align="center">
  <img src="docs/sharedgpt.svg" width="100%" alt="SharedGPT · Общий чат GPT — Send this file to John"/>
</p>

<p align="center">
  <strong>English</strong>　·　<a href="README.ru.md"><strong>Русский</strong></a>
</p>

# Shared GPT Chat for Windows

Create a private room for your team, invite people with a code and share files up to **4 GiB**. Each person signs in with their own ChatGPT account. You choose which messages, answers and files to share. Your other ChatGPT conversations stay separate.

**[Download for Windows x64 ↗](https://github.com/proff8282free0-hash/SharedGPT/releases/latest/download/SharedGPT-Windows-x64.zip)**  ·  [Open the web app](https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/)  ·  [Read the Wiki](https://github.com/proff8282free0-hash/SharedGPT/wiki)  ·  [Release notes and SHA-256](https://github.com/proff8282free0-hash/SharedGPT/releases/latest)

> **Version 1.4.0** · English and Russian · Independent project, unaffiliated with OpenAI. Both Windows executables are unsigned. Check the [ZIP checksum](docs/releases/SHA256SUMS.txt) before opening the app.

## Your first chat

1. **Sign in.** Extract the whole ZIP and start `Общий чат GPT.exe`. Select **English** if needed. Choose **Sign in with ChatGPT**, get the private 10-character code in your browser and enter it in the app.
2. **Invite your team.** Choose **New chat → Create chat → Invite → Create code**. Share only the **16-character invitation**. Others choose **Join with a code** and confirm the room name.
3. **Choose who can read your message.** By default the room sees it. Select a member before attaching a file to send it privately.

[Step-by-step setup](https://github.com/proff8282free0-hash/SharedGPT/wiki/Quick-start) · [Screenshots](https://github.com/proff8282free0-hash/SharedGPT/wiki/Screenshots) · [Troubleshooting](https://github.com/proff8282free0-hash/SharedGPT/wiki/Troubleshooting)

## Share from Classic or Codex

Open the room and choose **ChatGPT Classic and Codex**. Each person can connect their own apps. No personal plugin setup is required for the Windows panel.

| What you want to send | What to type |
| --- | --- |
| The file Classic just created | `Send this file to John` |
| One file from several cards | `Send John file report.pdf` |
| A short private message | `Send John: Ready` |
| A local file with Codex | `Use shared-gpt-chat to send C:\Reports\week.pdf privately to John in Design.` |

While **Commands in Classic** is on, the panel reads the active Classic input. Check the preview and press Enter. This sends the command without another click, even for pasted text. Check the **panel receipt** before trying again. Ambiguous names stop delivery. Codex asks you to verify local file transfers in Windows.

[Classic and Codex guide](https://github.com/proff8282free0-hash/SharedGPT/wiki/Classic-and-Codex) · [File limits and privacy](https://github.com/proff8282free0-hash/SharedGPT/wiki/Files-and-privacy)

<details>
<summary>Preview the Windows app</summary>

![Sign in to Shared GPT Chat in English](docs/images/sign-in-en.png)

![A demonstration room with a private spreadsheet attachment, Russian interface](docs/images/conversation.png)

</details>

## Privacy and support

The service stores chat history and files on the server. **There is no end-to-end encryption.** Anyone with an active invitation can sign in, join and read the shared history. Never publish invitation codes, sign-in codes or private content in bug reports.

[Ask a question](https://github.com/proff8282free0-hash/SharedGPT/discussions) · [Report a bug](https://github.com/proff8282free0-hash/SharedGPT/issues/new/choose) · [Inspect the source](docs/Project.md) · [Source terms](NOTICE.md)

Source is published for inspection. No license to reuse the project's original source code is granted. Third-party notices remain in effect.