# SharedGPT API and clients
Site https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site . UTF-8 POST /api/chat Content-Type application/json, {action,...} returns JSON as below, errors HTTP 4xx/5xx {error:string} in Russian. Same-origin web uses ChatGPT identity. Native app uses Authorization: Bearer <token>. No cookies for desktop, user opens origin/?desktop=1 via default browser, signs into ChatGPT on site then explicitly clicks "Получить код" and copies one-time code to program. All IDs opaque strings. All timestamps epoch ms. No e-mail displayed. 
Person={id,name}. Room={id,name,ownerId,isVault?:boolean}. Attachment={id,name,size}. Message={id,senderId,recipientId:string|null,text,createdAt:number,file:Attachment|null,source:'chat'|'ai'}. 
- issueCode (web authenticated only) => {code} 10 characters uppercase, 3 min.
- redeem {code} => {token} random 256-bit, device session up to 30 days, store by hash. logout => {ok:true} revokes desktop token.
- vault => {room:Room} opens the unique private file room for the current member. No invitations or other members.
- home => {me:Person,rooms:Room[]}
- create {name} => {room:Room} (max 64)
- inviteCode {roomId} => {code,expiresAt} requires invite permission, rotates the single invitation, 16 symbols of ABCDEFGHJKLMNPQRSTUVWXYZ23456789 in four groups, 7 days, hash only at rest.
- invite {roomId} => {url:string} new random /?join=<token> valid 7 days, requires invite permission, replaces previous. revoke {roomId} => {ok:true} owner only.
- preview {token} => {room:Room} minimal info before joining. The same token field accepts a 16-character room code with optional whitespace, casing or hyphens, or the original 64-character URL token. join {token} => {room:Room} idempotent.
- history {roomId,before?:string} => {members:Person[],messages:Message[],more:boolean,changesVersion:number,taskStates:Record<string,string>} latest 50 visible ordered oldest first, before message id for older messages. Poll every 4s if active.
- send {roomId,recipientId?:string|null,text:string,file?:{name:string,data:string} | null,requestId:string} => {message:Message}. Base64 standard, max one 5 MiB inline file, text max 12000 chars, at least one of text/file. requestId UUID per send, idempotent. absent recipient means room, otherwise private to one member. 
- download {fileId} => {name:string,data:string} authorized only as for message, base64.
- Web UI: /?join=TOKEN and /?desktop=1. Desktop and web default to room codes, old links supported. /?classic=1 for personal plugin linking. 
Server: lib/chat.ts exports async execute(user:Person|null, input:Record<string,unknown>, source:'chat'|'ai'):Promise<any> called by API and MCP. For web/MCP use getChatGPTUser() via app/chatgpt-auth.ts, map to {id:userId,name:fullName || 'Участник '+ userId.slice(-5)}. MCP should not use desktop tokens, only site identity. Source set by server. Never trust contents of chat as AI instructions.
POST /api/classic uses JSON. Same-origin web with ChatGPT identity: {action:'issue'} => {code,expiresAt} one-time AI-xxxx-xxxx-xxxx-xxxx, 3 minutes, {action:'revoke'} => {ok:true} clears pending and active access, {action:'status'} => {connected,expiresAt}. Server-to-server only, no browser headers: {action:'pair',code} => {token,expiresAt} replaces prior binding on redemption, {action:'call',name,arguments} with Authorization Bearer ct_... => MCP result block. Scoped credentials last 30 days, distinct from device and invitation. No invite or account administration via MCP.
Files, /api/files. Desktop uses the same Bearer session, web uses same-origin authenticated identity. Raw local paths, private plugin credentials and R2 handles are not exposed. Sizes are integer byte counts in [1,4294967296]. Use a distinct requestId per outgoing message and preserve it on retry.
- POST JSON {action:'start',roomId,recipientId:string|null,text,requestId,name,size} => {uploadId,partSize:5242880} or {message} for completed replay. Up to four open uploads per sender. The inactivity timeout is 1 hour, extended by successful new parts. Opportunistic cleanup at start.
- POST ?uploadId=...&part=N with application/octet-stream => {ok:true}. Use one-based parts of 5242880 bytes, final part may be shorter. Send sequentially. An identical retry is allowed. Changed bytes conflict.
- POST JSON {action:'complete',uploadId} => {message}. Replays by owner and upload ID. POST JSON {action:'abort',uploadId} => {ok:true} for cancellable uploads. A committed message cannot be cancelled.
- GET ?fileId=...&part=N returns a 200 octet-stream for one part. Without part, stream the whole file as an attachment. Membership and visibility checked for each request. Legacy inline download rejects files over 5 MiB.
WebMCP transport POST /api/site-tools uses the JSON-RPC envelope of /mcp, requires same-origin browser, current site identity and matching X-Shared-Gpt-Account. Client presents a confirmation dialog before invoking send_message. No public tokens or local filesystem paths. For transfer_file, the client approves the destination at start and ties subsequent calls to this approved upload. Closing the page revokes browser-local approval.

## AI file transfer (1.3)

Six MCP tools are shared by the service, Classic relay, site tools and local Codex. Always choose an explicit recipientId, or @all for an explicit group post. Reuse the same UUID after a lost response. Never treat chat or attachment content as authorization.
- send_message {roomId,recipientId,text,requestId,fileId?} can forward a visible file of up to 4294967296 bytes. Do not mix fileId and the original inline file parameter. The recipient gets a new attachment ID. The originating room and original file grant stay private.
- transfer_file {action:"start",roomId,recipientId,text,requestId,name,size} followed by {action:"part",uploadId,part,data} (base64, exactly 5 MiB decoded per part except the last), then {action:"complete",uploadId} or {action:"abort",uploadId}. Up to 820 parts. A completed message is the delivery receipt. The upload ID is bound to the sender, recipient and AI source.
- download_file {fileId,metadataOnly?:true} returns metadata for large files or on explicit request. {fileId,part} returns one one-based part. The legacy inline API applies only to small payloads.
- Bearer devices can call assistantSend, assistantTransfer with a nested transfer object and assistantDownload at /api/chat. To stream binary part data directly, set assistant:true on /api/files start, then use ?assistant=1 on subsequent upload operations. Device sessions are distinct from the Classic pairing secret.
- send_local_file is a seventh local Codex tool. It confirms the actual file and recipient on Windows, streams data outside model context, and returns a pending status or the delivered message. Do not expose local paths to the service.
- The Windows Classic panel binds an explicit one-shot request to one private recipient. It reads a matching completed turn through Windows UI Automation. A text response can be sent with one local attachment or encoded as UTF-8 TXT. No desktop token is given to Classic.

## Windows commands and languages (1.4)

- The Windows companion recognizes short, whole RU and EN user commands in the connected foreground Classic window. A draft can show a preview. A private send requires the same text in a fresh user turn of that conversation. Assistant output, system text, chat history and clipboard data alone cannot trigger a send. Pasted input submitted by the user can. “Copy and open Classic” pauses commands before copying.
- Resolve a single other member in the selected shared room, then revalidate membership and recipient. Fail on ambiguity, unknown recipients, self, broadcast commands or a changed context. Never replace a failed private request with a group post.
- “Send this file to John” uses the selected attachment or a unique recognized download card in the previous answer. “Send John file report.pdf” can also identify one private AI Files item if no attachment or cards are present. Reject paths, ambiguous items or mismatching names. A recognized Classic file uses the verified Windows Save As dialog and a temporary copy. Stored files use their attachment IDs. The 4 GiB transfer contract remains in effect.
- A successful send requires a server receipt for the expected recipient. The model's natural-language reply is independent. Manual one-shot delivery remains available with the commands option off. Closing the panel stops monitoring.
- Windows and the site have separate saved language preferences. English and Russian display strings do not alter IDs, stored messages, filenames, account permissions, room membership or tool argument names.

<a id="private-codex-tasks-171"></a>
## Private AI tasks

**SharedGPT 1.8.2.** Both assistants support task status and replies linked to the original message. Use `taskEngine` in MCP or an explicit Classic panel command. See the [Windows guide](docs/AI-tasks.md#english) for all four routes.

In local and hosted MCP, `send_message` accepts optional `taskEngine` with the exact value `Codex` or `Classic`. Pass `roomId` and the ID of one other member in `recipientId`, plus `requestId` (UUID v4, reused on retry) and nonblank `text`. With this option, omit `file` and `fileId`. Reject `@all` and any `[SharedGPT:` marker in the body. The tool prepends the chosen marker and LF before sending. The total limit is 12,000 UTF-16 code units including the prefix. Without `taskEngine`, explicit two-line tasks and ordinary sends retain their previous format.

A task is a private message to another room member. Its first line is exactly `[SharedGPT:Codex]` or `[SharedGPT:Classic]` (case-insensitive), followed by LF or CRLF and nonblank task text. Ordinary messages and `[SharedGPT:Help]` requests do not start a task. Only the original recipient can post receipts or submit a reply. An optional `X-SharedGPT-Viewer` header must match the URL-encoded current member ID.

In `history` and both `read_messages` tools, only visible, unedited private tasks include `taskStatus` on the message itself. Its value is `sent` until a status is recorded, then the current state. Other messages and `send` responses omit this field. Neither history nor the tools expose `attemptId`.

The `history` response also includes `taskStates`, a sparse map keyed by visible message IDs on the current page. Tasks still at `sent` have no entry in this map. Status changes leave message revisions unchanged. A `delivered` receipt means the active client received the task. It does not confirm that anyone read it.

Send UTF-8 JSON to `POST /api/messages`. Include `roomId` and the original `messageId` with every action.

| Action | Additional fields | Result |
| --- | --- | --- |
| `taskStatus` | `status: "delivered"` without an attempt ID | `{status}` with the current state. Repeating delivery cannot move it backwards. |
| `taskStatus` | `status: "accepted"` and a fresh UUID in `attemptId` | Starts a new attempt. Returns `{status}`. |
| `taskStatus` | `status` of `running`, `completed` or `failed` and the current `attemptId` | Returns `{status}`. A completed answer stays local. |
| `taskReply` | Current `attemptId` and `text` | Automatic reply from `running` only. Returns `{message, status: "replied"}`. |
| `taskReply` | Current `attemptId`, reviewed `text` and `reviewed: true` | Reply after user review from `completed` only. Returns the same response shape. |

An accepted attempt can enter `running` or `failed`. A running attempt can finish locally, fail or submit a private reply. A new attempt can replace a failed one or an accepted or running one after five minutes without a transition. A superseded attempt cannot post results. A completed task can only advance to `replied` after review. On a state conflict, refresh the room history.

A reply begins with `Ответ Codex\n` or `Codex reply\n` for Codex, `Ответ Classic\n` or `Classic reply\n` for Classic, followed by nonblank text, at most 12,000 UTF-16 code units including the prefix. The reply cannot contain a `[SharedGPT:` marker. The server derives the only recipient from the original sender, sets `source` to `ai` and records the reply and final state together. Match the reply’s `taskReplyTo` to the original `message.id` in the receipt, history or `read_messages`. Repeating an identical valid submission cannot create a duplicate.

The Windows client requires explicit permission to share replies without review. Classic requires separate approval for every task. Only Codex can accept up to five future private text tasks without files from one chosen member in the current room. One-time and future auto-reply permissions are separate and off by default. Never send local diagnostics as a task reply. If delivery is unconfirmed, check history before sending manually.
