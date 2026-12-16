"use client";
import {useLanguage, LanguagePicker} from "./Language";
import {translateError} from "./labels";
import {EmojiTray, RoomEditor} from "./RoomEditor";
import {checkTaskFile, messageLimit, sendRestriction, splitHelp, splitTask, taskHeader, taskModels, type RoomSettings} from "./roomControls";
import {ChatImage} from "./ChatImage";
import {eligiblePng, visibleTo} from "./chatImages";
import {editable, MessageEditor, type ChatMessage as Msg} from "./MessageEditor";
import {applyOlderStates, messageTask, olderTaskPage, withTaskStates, type TimelineMessage} from "./taskStatus";
import {TaskProgress} from "./TaskProgress";
import {useCallback,useEffect,useEffectEvent,useRef,useState, type ClipboardEvent, type ReactNode} from "react";
import Image from "next/image";
import {Pencil, Trash2} from "lucide-react";
import {discard, MAX_FILE_BYTES, upload, type Checkpoint, type Progress} from "./transfer";
import {AtSign, Check, ChevronDown, CircleAlert, Clipboard, CodeXml, Copy, Download, FileText, FolderLock, KeyRound, LockKeyhole, LogOut, Menu, MessageCircle, Monitor, Paperclip, Plus, Search, Send, Settings2, Smile, Sparkles, UserRoundPlus, Users, X} from "lucide-react";

type User={id:string,name:string};
type Room=User & {ownerId:string,isVault?:true,settings?:RoomSettings};
type Doc={id:string,name:string,size:number};
type History={members:User[],messages:Msg[],more:boolean,settings?:RoomSettings,changesVersion:number,taskStates?:Record<string,string>};
type Dialog="create"|"join"|"invite"|"people"|"device"|"ai"|"classic"|"confirm"|"assignment"|"manage"|"emoji"|"editMessage"|"deleteMessage"|"";
type Props={signed:boolean,signIn:string,signOut:string,desktop:boolean,classic:boolean,join:string};

async function api<T>(action:string,value:Record<string,unknown>={},viewer?:string,endpoint:"/api/chat"|"/api/messages"="/api/chat",signal?:AbortSignal):Promise<T>{
  const headers=new Headers({"Content-Type":"application/json"});
  if(viewer)headers.set("X-SharedGPT-Viewer",encodeURIComponent(viewer));
  const timeout=AbortSignal.timeout(30000);
  const r=await fetch(endpoint,{method:"POST",cache:"no-store",headers,body:JSON.stringify({action,...value}),
    ...(signal?{mode:"same-origin",redirect:"error",signal:AbortSignal.any([signal,timeout])}:{signal:timeout})});
  if(r.status===401)throw Object.assign(new Error("Сеанс завершён. Обновите страницу для входа."),{status:401});
  const data=await r.json().catch(()=>({error:"Нет ответа сервера. Попробуйте ещё раз."})) as T & {error?:string};
  if(!r.ok||data.error)throw Object.assign(new Error(data.error||"Ошибка сервера"),{status:r.status});
  return data;
}
function delivered(roomId:string,messageId:string,viewer:string,signal:AbortSignal){
  return api<{status:string}>("taskStatus",{roomId,messageId,status:"delivered"},viewer,"/api/messages",signal);
}
const rasterImage=/^image\/(png|jpeg|webp|gif|bmp|avif)$/i;
function pastedImage(data:DataTransfer|null):File|string|undefined{
  const unavailable="Не удалось вставить изображение. Прикрепите его через скрепку.";
  if(!data)return;
  try{
    // Both lists can describe the same file. Ignore alternate HTML and text
    // representations of an image, keeping the draft's caption intact.
    const files=Array.from(data.files??[]);
    const items=Array.from(data.items??[]).filter(item=>item.kind==="file");
    const image=files.find(file=>file.type.startsWith("image/"));
    const item=items.find(item=>item.type.startsWith("image/"));
    if(!image&&!item){
      if(!files.length&&!items.length&&data.types?.includes("Files"))return unavailable;
      return;
    }
    if(files.length>1||items.length>1)return "Вставьте одно изображение за раз.";
    const source=image??item?.getAsFile();
    if(!source)return unavailable;
    if(!rasterImage.test(source.type))return "Этот формат изображения можно прикрепить через скрепку.";
    if(source.name)return source;
    return new File([source],"screenshot."+source.type.slice(6),{type:source.type});
  }catch{return unavailable}
}
function AttachmentIcon({file}:{file:File}){
  const [preview,setPreview]=useState<{file:File,url:string}>();
  useEffect(()=>{
    if(!rasterImage.test(file.type))return;
    let url:string;
    try{url=URL.createObjectURL(file)}catch{return}
    const image=new window.Image();
    image.onload=()=>setPreview({file,url});
    image.src=url;
    return ()=>{image.onload=null;URL.revokeObjectURL(url)};
  },[file]);
  return preview?.file===file?<Image className="thumbnail" src={preview.url} width={84} height={60} alt="" unoptimized/>:<FileText/>;
}
function FileProgress({state,total,cancel}:{state:Progress,total:number,cancel:()=>void}){
  const {t,size}=useLanguage();
  const {stage,sent,retry}=state;
  const caption=retry?t("Повтор ")+retry+t(" из 2"):stage==="starting"?t("Подготовка…"):
    stage==="finishing"?t("Завершаем отправку…"):stage==="cancelling"?t("Останавливаем…"):
    size(sent)+t(" из ")+size(total);
  return <div className="upload">
    <div>
      <small><span>{caption}</span><b>{Math.floor(sent*100/total)}%</b></small>
      <progress aria-label={t("Загрузка файла")} max={total} value={sent}/>
    </div>
    {(stage==="starting"||stage==="sending")&&<button className="soft" onClick={cancel}>{t("Отменить")}</button>}
  </div>
}
function Brand(){const {t}=useLanguage();return <div className="brand"><Image alt="" src="/favicon.svg" width={36} height={36} unoptimized loading="eager"/>{t("Общий чат GPT")}</div>}
function Icon({name,person=false}:{name:string,person?:boolean}){
  let k=0;for(const c of name)k=(k*7+c.charCodeAt(0))%5;
  return <span aria-hidden className={"avatar color"+k+(person?" round":"")}>{Array.from(name.trim())[0]?.toUpperCase()}</span>
}
function Illustration(){
  return <div className="art" aria-hidden>
    <svg viewBox="0 0 420 340" fill="none">
      <g stroke="#c3bfff" strokeWidth="1.5"><circle cx="210" cy="170" r="152" strokeDasharray="4 7"/><circle cx="210" cy="170" r="119"/></g>
      <g transform="rotate(8 248 209)"><path d="M167 146H320Q350 146 350 176V244Q350 274 320 274H305V306L255 274H167Q138 274 138 244V176Q138 146 167 146" fill="#b4a9ff"/><path d="M224 220H311M224 239H280" stroke="#fff" strokeWidth="10" strokeLinecap="round"/></g>
      <g transform="rotate(-8 165 136)"><path d="M90 67H235Q264 67 264 96V171Q264 200 235 200H150L102 236V200H90Q60 200 60 170V96Q60 67 90 67" fill="#5c50dc"/>
      <g fill="#fff"><circle cx="122" cy="133" r="11"/><circle cx="162" cy="133" r="11"/><circle cx="202" cy="133" r="11"/></g></g>
      <path d="M298 31Q300 58 326 60Q300 62 298 89Q296 62 270 60Q296 58 298 31" fill="#ffae4d"/><path d="M76 236Q77 253 95 255Q77 257 76 274Q75 257 57 255Q75 253 76 236" fill="#5c50dc"/>
    </svg>
    <span className="articon clip"><Paperclip/></span><span className="articon code"><CodeXml/></span>
  </div>
}
function Pop({title,children,close}:{title:string,children:ReactNode,close:()=>void}){
  const {t}=useLanguage();
  const ref=useRef<HTMLDialogElement>(null);
  useEffect(()=>{const el=ref.current!;el.showModal();return ()=>el.close()},[]);
  return <dialog ref={ref} onCancel={e=>{e.preventDefault();close()}} aria-label={title}>
    <header><h2>{title}</h2><button className="icon" aria-label={t("Закрыть")} onClick={close}><X/></button></header>{children}
    <LanguagePicker/>
  </dialog>
}
function Assignment({doc,me,rooms,done}:{doc:Doc,me:User,rooms:Room[],done:()=>void}){
  const {t,size}=useLanguage();
  const [roomId,setRoomId]=useState(""),[recipientId,setRecipientId]=useState("");
  const [members,setMembers]=useState<User[]>(),[failed,setFailed]=useState(false);
  const [restricted,setRestricted]=useState(false);
  const [manual,setManual]=useState(false),[saving,setSaving]=useState(false);
  useEffect(()=>{
    if(!roomId)return;
    let active=true;
    void Promise.all([
      api<{members:User[]}>("members",{roomId}),
      api<{settings:RoomSettings}>("roomSettings",{roomId})
    ]).then(([result,{settings}])=>{
      if(!active)return;
      if(!result.members.some(person=>person.id===me.id))throw Error();
      const {files,direct,ai}=settings.permissions;
      if(!files||!direct||!ai){setRestricted(true);return}
      setMembers(result.members.filter(person=>person.id!==me.id));
    }).catch(()=>{if(active)setFailed(true)});
    return ()=>{active=false};
  },[roomId,me.id]);
  const destination=rooms.find(r=>!r.isVault&&r.id===roomId);
  const person=members?.find(u=>u.id===recipientId&&u.id!==me.id&&u.id!=="@all");
  // Keep the copied instruction free of names, filenames and other user-controlled prose.
  const prompt=destination&&person?
    t("В «Общем чате GPT» отправь уже загруженный файл лично через send_message. ")+
    t("Используй fileId ")+JSON.stringify(doc.id)+", roomId "+JSON.stringify(destination.id)+
    ", recipientId "+JSON.stringify(person.id)+t(", пустую подпись и новый UUID запроса. ")+
    t("Не скачивай файл, не меняй адресата и не отправляй всему чату. Дождись подтверждения инструмента."):"";
  async function copy(){
    if(!prompt||saving)return;
    setSaving(true);
    try{await navigator.clipboard.writeText(prompt);done()}
    catch{setManual(true);setSaving(false)}
  }
  return <section className="stack assignment">
    <p className="example"><FileText/> {doc.name} · {size(doc.size)}</p>
    {!rooms.length?<p>{t("Создайте общий чат или войдите по коду. Затем выберите получателя.")}</p>:
    <>
      <label>{t("Чат")}<select value={roomId} disabled={saving} onChange={e=>{
        setMembers(undefined);setRecipientId("");setFailed(false);setRestricted(false);setManual(false);setRoomId(e.target.value);
      }}>
        <option value="">{t("Выберите чат")}</option>
        {rooms.map(r=><option key={r.id} value={r.id}>{r.name} · {r.id.slice(-5)}</option>)}
      </select></label>
      {roomId&&(failed?<p role="alert">{t("Не удалось проверить участников. Выберите чат заново.")}</p>:
        restricted?<p role="status">{t("Владелец чата ограничил это действие.")}</p>:
        !members?<small role="status">{t("Загружаем участников…")}</small>:
        !members.length?<p>{t("В этом чате пока нет других участников.")}</p>:
        <label>{t("Лично кому")}<select value={recipientId} disabled={saving} onChange={e=>{setManual(false);setRecipientId(e.target.value)}}>
          <option value="">{t("Выберите участника")}</option>
          {members.map(u=><option key={u.id} value={u.id}>{u.name} · {u.id.slice(-5)}</option>)}
        </select></label>)}
      {person&&destination&&<p><b>{person.name}</b>{t(" получит файл лично в чате «")}{destination.name}{t("», когда вы отправите поручение подключённому ИИ и подтвердите действие, если потребуется.")}</p>}
      {manual&&<label>{t("Скопируйте поручение вручную и закройте окно")}<textarea rows={6} readOnly value={prompt} onFocus={e=>e.target.select()}/></label>}
      <button className="primary" disabled={!prompt||saving} onClick={copy}><Copy/>{t("Скопировать поручение")}</button>
      <small>{t("Вставьте поручение в свой диалог с подключённым ИИ. Копирование само по себе ничего не отправляет.")}</small>
    </>}
  </section>
}
function Device({me,report}:{me:User,report:(error:unknown)=>void}){
  const {t}=useLanguage();
  const [code,setCode]=useState(""), [wait,setWait]=useState(false), [copied,setCopied]=useState(false);
  useEffect(()=>{if(code){const t=setTimeout(()=>setCode(""),180000);return ()=>clearTimeout(t)}},[code]);
  return <div className="stack">
    <p>{t("Вы вошли как ")}<b>{me.name}</b>{t(". Введите код в окне программы «Общий чат GPT» на своём компьютере.")}</p>
    {code?<><div className="pin">{code}</div><button className="primary" onClick={async()=>{try{await navigator.clipboard.writeText(code);setCopied(true)}catch{report(new Error("Выделите и скопируйте код вручную"))}}}>{copied?<Check/>:<Copy/>}{copied?t("Код скопирован"):t("Скопировать код")}</button></>:
    <button className="primary" disabled={wait} onClick={async()=>{try{setWait(true);setCopied(false);setCode((await api<{code:string}>("issueCode")).code)}catch(e){report(e)}finally{setWait(false)}}}><Monitor/>{t("Получить код")}</button>}
    <small>{t("Действует 3 минуты и даёт доступ к вашим чатам на этом устройстве. Никому его не отправляйте.")}</small>
  </div>
}
type Connection={connected:boolean,expiresAt:number|null};
async function classicApi<T>(action:"issue"|"status"|"revoke"):Promise<T>{
  const r=await fetch("/api/classic",{method:"POST",cache:"no-store",headers:{"Content-Type":"application/json"},body:JSON.stringify({action}),signal:AbortSignal.timeout(15000)});
  const data=await r.json().catch(()=>({error:"Нет ответа сервера"})) as T & {error?:string};
  if(!r.ok||data.error)throw new Error(data.error||"Ошибка подключения");
  return data;
}
function ClassicPanel({me,report}:{me:User,report:(error:unknown)=>void}){
  const {t,day}=useLanguage();
  const [state,setState]=useState<Connection>(),[code,setCode]=useState(""),[wait,setWait]=useState(false),[copied,setCopied]=useState(false);
  const [notice,setNotice]=useState(""),[confirm,setConfirm]=useState(false);
  // Only a new code should restart the three-minute timer.
  const onStatus=useEffectEvent((next:Connection)=>{
    if(code&&next.connected&&next.expiresAt!==state?.expiresAt){
      setCode("");setNotice("Готово. Выберите плагин в Classic и попросите показать ваши чаты.");
    }
    setState(next);
  });
  const onStatusError=useEffectEvent(report);
  useEffect(()=>{
    let cancelled=false;
    const check=async()=>{
      try{
        const s=await classicApi<Connection>("status");
        if(!cancelled)onStatus(s);
      }catch(e){if(!cancelled&&!code)onStatusError(e)}
    };
    if(!code){void check();return ()=>{cancelled=true}}
    const tick=setInterval(check,3500);
    const stop=setTimeout(()=>{setCode("");setNotice("Код истёк. Если вы ещё не подключились, получите новый.")},180000);
    return ()=>{cancelled=true;clearInterval(tick);clearTimeout(stop)}
  },[code]);
  const send=async(kind:"issue"|"revoke")=>{
    setWait(true);setCopied(false);setConfirm(false);setNotice("");
    try{
      if(kind==="issue")setCode((await classicApi<{code:string}>("issue")).code);
      else{await classicApi("revoke");setCode("");setState({connected:false,expiresAt:null});setNotice("Доступ личного плагина отозван. Участие в чатах сохранено.")}
    }catch(e){report(e)}finally{setWait(false)}
  };
  return <div className="stack">
    <p>{t("Ваш аккаунт · ")}<b>{me.name}</b></p>
    {notice&&<p className="example" role="status">{t(notice)}</p>}
    {state?.connected&&state.expiresAt&&<small><Check/>{t("Привязка действует до ")}{day(state.expiresAt)}</small>}
    {confirm?<><p>{t("Отключить личный плагин и отменить выданные коды привязки? Аккаунт программы и локальное подключение Codex продолжат работать.")}</p>
      <button className="primary" onClick={()=>send("revoke")}>{t("Отозвать доступ")}</button>
      <button className="plain" onClick={()=>setConfirm(false)}>{t("Отмена")}</button></>:
    <>
      {!code?<><p>{t("Этот раздел нужен только для дополнительного личного плагина. Панель Classic для Windows подключается из программы одной кнопкой без кода и плагина.")}</p>
      <p>{t("После привязки личный плагин сможет читать ваши чаты, получать файлы и отправлять сообщения от вашего имени в течение 30 дней.")}</p>
      <button className="primary" disabled={wait||(!state)} onClick={()=>send("issue")}><KeyRound/>{state?.connected?t("Получить код для замены"):t("Получить код привязки")}</button></>:
      <><p>{t("Введите код на странице ")}<b>{t("своего закрытого плагина")}</b>{t(" в течение трёх минут. Не отправляйте его в чат и другим людям.")}</p>
      <input aria-label={t("Код привязки Classic")} className="ticket" readOnly value={code} onFocus={e=>e.target.select()}/>
      <button className="primary" onClick={async()=>{try{await navigator.clipboard.writeText(code);setCopied(true)}catch{report(new Error("Выделите код и скопируйте его вручную"))}}}>{copied?<Check/>:<Copy/>}{copied?t("Скопировано"):t("Скопировать код привязки")}</button>
      <small>{t("Новое подключение заменит предыдущее. Код приглашения в чат для этой цели не подходит.")}</small></>}
      <button className="plain" disabled={wait} onClick={()=>setConfirm(true)}>{t("Отозвать доступ и коды привязки")}</button>
    </>}
  </div>
}
function err(e:unknown){return e instanceof Error && !/fetch|aborted|timed out|NetworkError/i.test(e.message)?e.message:"Не удалось связаться с сервером. Проверьте подключение."}
export default function Chat({signed,signIn,signOut,desktop,classic,join}:Props){
  const {t,size,day,format,locale}=useLanguage();
  const [me,setMe]=useState<User>(),[rooms,setRooms]=useState<Room[]>([]),[room,setRoom]=useState<Room>();
  const [members,setMembers]=useState<User[]>([]),[msgs,setMsgs]=useState<TimelineMessage[]>([]),[more,setMore]=useState(false),[ready,setReady]=useState(false);
  const [dialog,setDialog]=useState<Dialog>(""),[value,setValue]=useState(""),[invitation,setInvitation]=useState<{code:string,expiresAt:number}>(),[pending,setPending]=useState<Room>();
  const [text,setText]=useState(""),[to,setTo]=useState(""),[file,setFile]=useState<File>(),[filter,setFilter]=useState("");
  const [busy,setBusy]=useState(false),[error,setError]=useState(""),[syncError,setSyncError]=useState(""),[copied,setCopied]=useState(false),[nav,setNav]=useState(false);
  const timeline=useRef<HTMLDivElement>(null),fileInput=useRef<HTMLInputElement>(null),box=useRef<HTMLTextAreaElement>(null);
  const feed=useRef<TimelineMessage[]>([]);useEffect(()=>{feed.current=msgs},[msgs]);
  const nextOlderCheck=useRef(0);
  const historyEpoch=useRef(0),changesVersion=useRef(0);
  const request=useRef(""),active=useRef(""),drafts=useRef(new Map<string,{text:string,to:string,file?:File,requestId:string}>());
  const controller=useRef<AbortController|null>(null), checkpoints=useRef(new Map<string,Checkpoint>());
  const [progress,setProgress]=useState<Progress>();
  const [assignment,setAssignment]=useState<Doc>(),[assigned,setAssigned]=useState("");
  const transferring=!!progress;
  useEffect(()=>{
    if(!transferring)return;
    const warn=(e:BeforeUnloadEvent)=>{e.preventDefault();e.returnValue=true};
    window.addEventListener("beforeunload",warn);
    return ()=>window.removeEventListener("beforeunload",warn);
  },[transferring]);
  useEffect(()=>()=>controller.current?.abort(),[]);
  function editDraft(){
    if(!request.current)return;
    void discard(checkpoints.current.get(request.current));
    checkpoints.current.delete(request.current);request.current="";
  }
  function attach(chosen:File){
    if(room?.settings?.permissions.files===false){setError("Владелец отключил для вас отправку файлов.");return}
    if(room?.settings&&splitTask(text).model==="Help"){setError("К заявке на помощь нельзя прикрепить файл.");return}
    if(file){setError("Сначала уберите прикреплённый файл.");return}
    if(chosen.size>MAX_FILE_BYTES||!chosen.size){setError("Выберите непустой файл до 4 ГиБ.");return}
    editDraft();setFile(chosen);setError("");
  }
  function removeFile(){
    editDraft();setFile(undefined);setError("");box.current?.focus();
  }
  function paste(event:ClipboardEvent<HTMLTextAreaElement>){
    if(busy||event.defaultPrevented)return;
    const image=pastedImage(event.clipboardData);
    if(!image)return;
    event.preventDefault();
    if(typeof image==="string")setError(image);
    else attach(image);
  }
  function cancelUpload(){
    if(!controller.current)return;
    controller.current.abort();
    setProgress(old=>old&&{...old,stage:"cancelling",retry:0});
  }
  const report=(e:unknown)=>setError(err(e));
  function open(d:Dialog){setError("");setValue("");setInvitation(undefined);setCopied(false);setDialog(d);setNav(false)}
  function close(){if(busy)return;open("");if(location.search)window.history.replaceState(null,"","/")}
  function applySettings(id:string,settings:RoomSettings){
    // A previous history request can finish after the owner's update.
    const update=(r:Room)=>r.id!==id||r.isVault||(r.settings&&r.settings.version>=settings.version)?r:{...r,settings,name:settings.name};
    setRoom(old=>old&&update(old));
    setRooms(old=>old.map(update));
  }
  function forgetRoom(id:string,deleted=false){
    setRooms(old=>old.filter(entry=>entry.id!==id));
    drafts.current.delete(id);
    if(active.current!==id)return;
    active.current="";controller.current?.abort();editDraft();
    setRoom(undefined);setReady(false);setMsgs([]);setMembers([]);setMore(false);
    setFile(undefined);setText("");setTo("");setSyncError("");setInvitation(undefined);
    setDialog(old=>["manage","people","emoji","invite","editMessage","deleteMessage","assignment"].includes(old)?"":old);
    setError(deleted?"":"Чат удалён или недоступен.");
  }
  const onRoomLost=useEffectEvent(forgetRoom);
  function select(r:Room){
    setNav(false);if(r.id===room?.id)return;
    if(room)drafts.current.set(room.id,{text,to,file,requestId:request.current});
    const draft=drafts.current.get(r.id);drafts.current.delete(r.id);
    setText(draft?.text||"");setFile(draft?.file);setTo(r.isVault?"":draft?.to||"");setAssigned("");
    active.current=r.id;request.current=draft?.requestId||"";setRoom(r);setReady(false);setMsgs([]);setMembers([]);setMore(false);setSyncError("");setError("");
  }
  const onHomeLoaded=useEffectEvent(async (data:{me:User,rooms:Room[]})=>{
    setMe(data.me);setRooms(data.rooms);
    const first=data.rooms.find(r=>!r.isVault)??data.rooms[0];
    if(first&&!active.current)select(first);
    if(desktop)open("device");
    else if(classic)open("classic");
    else if(join){setValue(join);setDialog("join");await preview(join)}
  });
  useEffect(()=>{
    if(!signed)return;
    let cancelled=false;
    void api<{me:User,rooms:Room[]}>("home")
      .then(data=>{if(!cancelled)return onHomeLoaded(data)})
      .catch(e=>{if(!cancelled)setError(err(e))});
    return ()=>{cancelled=true};
  },[signed]);
  const rid=room?.id,viewer=me?.id;
  const historyReplaced=useEffectEvent((messages:Msg[])=>{
    if(assignment&&!messages.some(m=>m.file?.id===assignment.id)){
      setAssignment(undefined);setAssigned("");
      if(dialog==="assignment"){setDialog("");setError("Сообщение недоступно.")}
    }
  });
  const expireSession=useCallback(()=>{
    // Never mix the old history or its private canvases with a new account.
    active.current="";controller.current?.abort();drafts.current.clear();
    setMe(undefined);setRoom(undefined);setRooms([]);setMembers([]);setMsgs([]);
    setFile(undefined);setText("");setTo("");setDialog("");setReady(false);
    setError("Сеанс завершён. Обновите страницу для входа.");
  },[]);
  useEffect(()=>{
    if(!rid||!viewer||!ready||dialog||nav)return;
    let activeRead:AbortController|undefined;
    function cancel(){activeRead?.abort()}
    async function checkOlder(){
      const now=performance.now();
      if(activeRead||now<nextOlderCheck.current||active.current!==rid||!timeline.current||!viewer)return;
      const plan=olderTaskPage(feed.current,timeline.current,viewer);
      if(!plan)return;
      const epoch=historyEpoch.current;
      const read=new AbortController();
      activeRead=read;nextOlderCheck.current=now+20000;
      const timeout=window.setTimeout(()=>read.abort(),4000);
      try{
        const page=await api<History>("history",{roomId:rid,before:plan.before},viewer,"/api/chat",read.signal);
        if(read.signal.aborted||active.current!==rid||historyEpoch.current!==epoch||
           page.changesVersion!==changesVersion.current||!page.taskStates)return;
        const updates=plan.changes(page.taskStates);
        if(updates.size)setMsgs(old=>applyOlderStates(old,updates));
      }catch{
        // The regular history request handles session loss and connectivity.
      }finally{window.clearTimeout(timeout);activeRead=undefined}
    }
    const timer=window.setInterval(checkOlder,4000);
    window.addEventListener("blur",cancel);
    window.addEventListener("pagehide",cancel);
    document.addEventListener("visibilitychange",cancel);
    return ()=>{
      window.clearInterval(timer);cancel();
      window.removeEventListener("blur",cancel);
      window.removeEventListener("pagehide",cancel);
      document.removeEventListener("visibilitychange",cancel);
    };
  },[rid,viewer,ready,dialog,nav]);
  useEffect(()=>{
    if(!rid||!viewer)return;
    let cancelled=false,running=false,first=true;
    async function update(){
      if(running||cancelled||document.hidden)return;
      running=true;try{
        const epoch=historyEpoch.current;
        const h=await api<History>("history",{roomId:rid},viewer);
        if(cancelled||active.current!==rid||epoch!==historyEpoch.current)return;
        if(h.settings&&rid)applySettings(rid,h.settings);
        const el=timeline.current,scroll=first||!el||el.scrollHeight-el.scrollTop-el.clientHeight<110;
        // A deletion can remove the last visible row or one on an older page.
        // Reset the whole window in either case and invalidate in-flight pages.
        const replaced=first||h.changesVersion!==changesVersion.current;
        if(replaced){
          changesVersion.current=h.changesVersion;
          historyEpoch.current++;
          historyReplaced(h.messages);
        }
        const incoming=h.taskStates?withTaskStates(h.messages,h.taskStates):h.messages;
        setMembers(h.members);setMsgs(old=>{
          if(replaced||!old.length)return incoming;
          if(!incoming.length)return old;
          const i=old.findIndex(x=>x.id===incoming[0].id);
          if(i<0)return incoming;
          const added=old.slice(i+incoming.length);
          return [...old.slice(0,i),...incoming,...added];
        });
        if(replaced||(h.messages.length&&!feed.current.some(x=>x.id===h.messages[0].id)))setMore(h.more);setReady(true);setSyncError("");first=false;
        if(scroll)requestAnimationFrame(()=>{if(el)el.scrollTop=el.scrollHeight});
      }catch(e){
        if(cancelled)return;
        if(e instanceof Error&&"status" in e&&e.status===401){expireSession();return}
        if(rid&&e instanceof Error&&"status" in e&&e.status===403&&e.message==="Нет доступа к этому чату."){
          onRoomLost(rid);return;
        }
        setSyncError(err(e));
      }finally{running=false}
    }
    const sent=(event:Event)=>{
      if(event instanceof CustomEvent&&event.detail?.roomId===rid)void update();
    };
    void update();const t=setInterval(update,4000);document.addEventListener("visibilitychange",update);
    window.addEventListener("shared-gpt-sent",sent);
    return ()=>{cancelled=true;clearInterval(t);document.removeEventListener("visibilitychange",update);window.removeEventListener("shared-gpt-sent",sent)}
  },[rid,viewer,expireSession]);

  async function run(fn:()=>Promise<void>){if(busy)return;setBusy(true);setError("");try{await fn()}catch(e){report(e)}finally{setBusy(false)}}
  async function preview(raw:string){
    let token=raw.trim();
    if(token.includes("/")){const link=new URL(token);if(link.origin!==location.origin)throw Error("Вставьте ссылку именно на «Общий чат GPT»");token=link.searchParams.get("join")||""}
    if(!/^[a-f0-9]{64}$/.test(token)){
      if(/^ai-/i.test(token))throw Error("Это код для Classic. Попросите владельца прислать код чата.");
      token=token.replace(/[\s-]/g,"").toUpperCase();
      if(!/^[A-HJ-NP-Z2-9]{16}$/.test(token))throw Error("Введите код чата из 16 букв и цифр. Код входа в аккаунт здесь не подходит.");
    }
    const {room}=await api<{room:Room}>("preview",{token});setPending(room);setValue(token);setDialog("confirm")
  }
  function submitRoom(){void run(async()=>{
    if(dialog==="join")return preview(value);
    const {room:r}=dialog==="create"?await api<{room:Room}>("create",{name:value.trim()}):await api<{room:Room}>("join",{token:value});
    setRooms(old=>[r,...old.filter(x=>x.id!==r.id)]);select(r);window.history.replaceState(null,"","/");open(dialog==="create"?"invite":"");
  })}
  function showVault(){
    setNav(false);
    void run(async()=>{
      const existing=rooms.find(r=>r.isVault);
      const vault=existing??(await api<{room:Room}>("vault")).room;
      if(!vault?.isVault||vault.ownerId!==me?.id)throw Error("Проверьте вход и обновите страницу.");
      if(!existing)setRooms(old=>[vault,...old.filter(r=>!r.isVault&&r.id!==vault.id)]);
      select(vault);
    })
  }
  function send(){if(!room||(!text.trim()&&!file)||!ready)return;void run(async()=>{
    if(room.isVault&&(to||room.ownerId!==me?.id))throw Error("Проверьте вход и обновите страницу.");
    if(to&&!members.some(u=>u.id===to))throw Error("Выберите получателя заново");
    let outgoing=text;
    if(room.settings){
      const restriction=sendRestriction(room.settings,to,text,file);
      if(restriction)throw Error(restriction);
      const task=splitTask(text);
      if(task.model){
        if(file)await checkTaskFile(file);
        if(active.current!==rid)return;
        outgoing=taskHeader(task.model)+task.body;
      }
    }
    const requestId=request.current||crypto.randomUUID();request.current=requestId;
    const draft={roomId:room.id,recipientId:to||null,text:outgoing,requestId};
    let message: Msg;
    if(file){
      const current=new AbortController();controller.current=current;
      try{
        const reply=await upload<Msg>(draft,file,checkpoints.current,current.signal,status=>{
          if(status.stage==="finishing")controller.current=null;
          setProgress(status);
        });
        message=reply.message;
      }catch(e){
        if(current.signal.aborted){request.current="";return}
        throw Error(err(e)+(room.isVault?" Нажмите «Сохранить», чтобы повторить.":" Нажмите «Отправить», чтобы повторить."));
      }finally{controller.current=null;setProgress(undefined)}
    }else{
      message=(await api<{message:Msg}>("send",draft)).message;
    }
    if(active.current!==rid)return;
    setMsgs(old=>old.some(m=>m.id===message.id)?old:[...old,message]);setText("");setFile(undefined);request.current="";
    requestAnimationFrame(()=>{if(timeline.current)timeline.current.scrollTop=timeline.current.scrollHeight;box.current?.focus()})
  })}
  const warning=error?<div className="warning" role="alert"><CircleAlert/>{translateError(locale,error)}<button aria-label={t("Скрыть ошибку")} className="icon" onClick={()=>setError("")}><X/></button></div>:null;
  const settings=room?.settings,rights=settings?.permissions;
  const privateAllowed=rights?.direct!==false;
  const {model,body}=settings?splitTask(text):{model:"",body:text};
  const blocked=model==="Help"&&file?"Уберите вложение, чтобы отправить заявку на помощь.":settings?sendRestriction(settings,to,text,file):"";
  const filesAllowed=rights?.files!==false&&model!=="Help";
  const prefix=taskHeader(model);
  const targetMessage=(dialog==="editMessage"||dialog==="deleteMessage")?msgs.find(m=>m.id===value&&m.senderId===me?.id):undefined;
  function saveMessage(expectedRevision:number,content?:string){
    if(!targetMessage||!rid||!viewer||expectedRevision!==targetMessage.revision)return;
    const removing=dialog==="deleteMessage";
    if(!removing&&(!editable(targetMessage,settings)||content===undefined||/\[SharedGPT:/i.test(content)))return;
    void run(async()=>{
      const request={roomId:rid,messageId:targetMessage.id,expectedRevision};
      try{
        const result=removing
          ? await api<{ok:true}>("delete",request,viewer,"/api/messages")
          : await api<{message:Msg}>("edit",{...request,text:content},viewer,"/api/messages");
        if(active.current!==rid)return;
        historyEpoch.current++;
        if("message" in result){
          const next=result.message;
          if(next.id!==targetMessage.id||next.senderId!==viewer||next.recipientId!==targetMessage.recipientId||
             next.revision<=expectedRevision)throw Error("Сообщение изменилось. Обновите переписку.");
          setMsgs(old=>old.map(m=>m.id===next.id&&m.revision<next.revision?next:m));
        }else{
          if(!result.ok)throw Error("Ошибка сервера");
          setMsgs(old=>old.filter(m=>m.id!==targetMessage.id));
          if(targetMessage.file){setAssigned("");setAssignment(undefined)}
        }
        open("");
      }catch(e){
        if(e instanceof Error&&"status" in e&&e.status===401){expireSession();return}
        throw e;
      }
    })
  }
  function changeModel(next:string){
    const nextText=taskHeader(next)+body;
    if(nextText.length>messageLimit){setError("Сократите сообщение до 12 000 символов.");return}
    editDraft();setText(nextText);setError("");box.current?.focus();
  }
  function addEmoji(emoji:string){
    const input=box.current;if(!input)return;
    const start=input.selectionStart,end=input.selectionEnd;
    const next=prefix+body.slice(0,start)+emoji+body.slice(end);
    if(next.length>messageLimit){setError("Сократите сообщение до 12 000 символов.");return}
    editDraft();setText(next);close();
    requestAnimationFrame(()=>{
      if(input!==box.current||active.current!==rid)return;
      input.focus();input.setSelectionRange(start+emoji.length,start+emoji.length);
    });
  }
  if(!signed)return <main className="login">
    <div className="login-top"><Brand/><LanguagePicker/></div><div className="welcome"><Illustration/><section>
    <h1>{classic?t("Подключение Classic"):desktop?t("Вход на компьютере"):join?t("Приглашение в чат"):t("Общий чат GPT")}</h1>
    <p>{classic?t("Войдите под тем же аккаунтом, что в программе. Вы сможете привязать свой личный плагин и управлять доступом."):desktop?t("Войдите в аккаунт ChatGPT, чтобы получить одноразовый код для программы."):join?t("Войдите через ChatGPT, чтобы увидеть название чата и принять приглашение."):t("Создайте чат, пригласите участников по коду и делитесь файлами и ответами ИИ.")}</p>
    <a className="primary" href={signIn} target="_top">{t("Войти через ChatGPT")}</a>
    <small><LockKeyhole/>{t("Переписку видят только участники чата")}</small>
    </section></div></main>;
  if(!me)return <div className="loading"><Brand/><LanguagePicker/>{warning||t("Загружаем чаты…")}{error&&<button onClick={()=>location.reload()}>{t("Повторить")}</button>}</div>;
  const name=(id:string)=>members.find(u=>u.id===id)?.name||t("Участник");
  const chats=rooms.filter(r=>!r.isVault);
  const visible=chats.filter(x=>x.name.toLowerCase().includes(filter.toLowerCase()));
  const plus=<button className="primary" disabled={transferring} onClick={()=>open("create")}><Plus/>{t("Создать чат")}</button>;
  const link=<button className="plain" disabled={transferring} onClick={()=>open("join")}><KeyRound/>{t("Войти по коду")}</button>;
  return <main className="app">
   {nav&&<button className="backdrop" onClick={()=>setNav(false)} aria-label={t("Скрыть меню")}/>}
   <aside className={nav?"shown":""}>
    <Brand/>{plus}{link}
    <button className={"plain vault-nav"+(room?.isVault?" chosen":"")} disabled={busy} onClick={showVault} aria-pressed={!!room?.isVault}><FolderLock/>{t("Файлы для ИИ")}</button>
    {chats.length>0&&<label className="search"><Search/><input placeholder={t("Поиск чатов")} aria-label={t("Поиск чатов")} value={filter} onChange={e=>setFilter(e.target.value)}/></label>}
    <h3>{t("Мои чаты ")}<span>{chats.length}</span></h3>
    <nav>{visible.map(r=><button key={r.id} className={r.id===rid?"chosen":""} onClick={()=>select(r)} disabled={busy}><Icon name={r.name}/><span className="truncate">{r.name}</span></button>)}
    {!visible.length&&<p>{filter?t("Таких чатов нет"):t("Здесь появятся ваши чаты")}</p>}</nav>
    <button className="plain" disabled={transferring} onClick={()=>open("ai")}><Sparkles/>{t("ChatGPT и Codex")}</button>
    <button className="plain" disabled={transferring} onClick={()=>open("device")}><Monitor/>{t("Вход на компьютере")}</button>
    <LanguagePicker/>
    <div className="account"><Icon name={me.name} person/><b className="truncate">{me.name}</b><a href={signOut} aria-label={t("Выйти из аккаунта")} title={t("Выйти")} target="_top" className="icon"><LogOut/></a></div>
   </aside>
   <section className="main" data-room-theme={settings?.theme}>
     <header className="bar"><button className="mobile icon" disabled={transferring} aria-label={t("Меню")} onClick={()=>setNav(true)}><Menu/></button>
      {room?.isVault?<><span className="avatar color0"><FolderLock/></span><div className="heading"><b>{t("Файлы для ИИ")}</b><small>{t("Личная папка")}</small></div></>:
      room?<><Icon name={room.name}/><div className="heading"><b className="truncate">{room.name}</b><button disabled={transferring} onClick={()=>open("people")}><Users/>{t("Участники · ")}{members.length}</button></div>
      {room.ownerId===me.id&&settings?.defaults&&<button className="soft invite manage" disabled={busy||!ready}
        aria-label={t("Настройки чата")} title={t("Настройки чата")} onClick={()=>open("manage")}><Settings2/><span>{t("Настройки чата")}</span></button>}
      {(room.ownerId===me.id||rights?.invite)&&<button className="soft invite" disabled={transferring} aria-label={t("Пригласить")} onClick={()=>open("invite")}><UserRoundPlus/><span>{t("Пригласить")}</span></button>}</>:<b>{t("Мои чаты")}</b>}
     </header>
     {!dialog&&warning}
     {syncError&&<div className="warning">{translateError(locale,syncError)}{t(" Повторяем подключение…")}</div>}
     {!room?<div className="empty"><Illustration/><h1>{t("Начните общение")}</h1><p>{t("Создайте чат или присоединитесь к друзьям")} <br/>{t("по коду приглашения.")}</p><div className="row">{plus}{link}</div></div>:
     <>
       <div ref={timeline} className="timeline">
       {more&&<button className="soft earlier" disabled={busy} onClick={()=>run(async()=>{
          const el=timeline.current!,h=el.scrollHeight,epoch=historyEpoch.current;
          const page=await api<History>("history",{roomId:rid,before:msgs[0].id},me.id);
          if(active.current!==rid||epoch!==historyEpoch.current)return;
          if(page.changesVersion!==changesVersion.current){
            window.dispatchEvent(new CustomEvent("shared-gpt-sent",{detail:{roomId:rid}}));
            return;
          }
          const incoming=page.taskStates?withTaskStates(page.messages,page.taskStates):page.messages;
          setMsgs(old=>[...incoming,...old]);setMore(page.more);requestAnimationFrame(()=>{el.scrollTop+=el.scrollHeight-h})
       })}>{t("Показать предыдущие")}</button>}
       {!msgs.length&&(room.isVault?<div className="empty"><span className="bigIcon"><FolderLock/></span>
       <h2>{ready?t("Добавьте файл для ИИ"):t("Загружаем файлы…")}</h2>
       {ready&&<><p>{t("Прикрепите файл до 4 ГиБ и сохраните его. Затем выберите «Поручение для ИИ», чтобы указать чат и получателя.")}</p>
       <button className="soft" disabled={busy||!!file} onClick={()=>fileInput.current?.click()}><Paperclip/>{t("Выбрать файл")}</button></>}</div>:
       <div className="empty"><span className="bigIcon"><MessageCircle/></span><h2>{ready?t("Начало переписки"):t("Загружаем сообщения…")}</h2>
       {ready&&<p>{members.length<2?t("Пригласите друзей по коду или напишите первое сообщение."):t("Отправьте первое сообщение или прикрепите файл.")}</p>}</div>)}
       {msgs.map((m,i)=>{
        if(!visibleTo(me.id,m.senderId,m.recipientId))return null;
        const mine=m.senderId===me.id;
        const task=!room.isVault&&m.recipientId?(messageTask(m)??splitHelp(m.text)):null;
        return <div key={m.id}>{(!i||day(m.createdAt)!==day(msgs[i-1].createdAt))&&<div className="date">{day(m.createdAt)}</div>}
        <article className={mine?"mine":""}>
         {!mine&&<Icon name={name(m.senderId)} person/>}
         <div className="bubble">
          <div className="meta"><b>{mine?t("Вы"):name(m.senderId)}</b>
           {m.recipientId&&<span><LockKeyhole/>{mine?t("Для ")+name(m.recipientId):t("Лично вам")}</span>}
           {m.source==="ai"&&<span><Sparkles/>{t("ИИ")}</span>}
           {task?.model&&<span><Sparkles/>{task.model==="Help"?t("Помощь на ПК"):t("Задание для ")+task.model}</span>}
           <time>{m.editedAt&&<span title={new Date(m.editedAt).toLocaleString(format)}>{t("изменено")} </span>}{new Date(m.createdAt).toLocaleTimeString(format,{hour:"2-digit",minute:"2-digit"})}</time>
           {mine&&Number.isSafeInteger(m.revision)&&<div className="message-tools">
             {editable(m,settings)&&<button disabled={busy} title={t("Изменить сообщение")} aria-label={t("Изменить сообщение")}
               onClick={()=>{open("editMessage");setValue(m.id)}}><Pencil/></button>}
             <button disabled={busy} title={t("Удалить сообщение")} aria-label={t("Удалить сообщение")}
               onClick={()=>{open("deleteMessage");setValue(m.id)}}><Trash2/></button>
           </div>}
          </div>
          {task&&task.model!=="Help"?
            <TaskProgress viewer={me.id} roomId={room.id} messageId={m.id} model={task.model} body={task.body} state={m.taskState}
              confirm={m.recipientId===me.id&&ready&&!nav&&!dialog} delivered={delivered} expire={expireSession}/>:
            m.text&&<div className="body">{task?.body||m.text}</div>}
          {task?.model==="Help"&&!mine&&<small className="help-note">{t("Эту заявку можно подтвердить только в приложении для Windows.")}</small>}
          {!room.isVault&&m.file&&eligiblePng(m.file)&&<ChatImage key={JSON.stringify([me.id,room.id,m.file.id])}
            file={m.file} viewer={me.id} expire={expireSession}/>}
          {m.file&&<a className="doc" href={"/api/files?fileId="+encodeURIComponent(m.file.id)} download={m.file.name} aria-label={t("Скачать ")+m.file.name+", "+size(m.file.size)}><FileText/><span>{m.file.name}<small>{size(m.file.size)}</small></span><Download/></a>}
          {room.isVault&&m.file&&<div className="vault-send">
            <button disabled={busy} onClick={()=>{setAssignment(m.file!);setAssigned("");open("assignment")}}><Sparkles/>{t("Поручение для ИИ")}</button>
            {assigned===m.file.id&&<small role="status"><Check/>{t("Скопировано. Вставьте в диалог с ИИ.")}</small>}
          </div>}
         </div>
        </article></div>})}
       </div>
       <div className="compose">
        {room.isVault?<small className="vault-privacy"><LockKeyhole/>{t("Доступ есть только у вас и подключённого ИИ.")}</small>:
        <div className="recipient">
          <label><AtSign/><select disabled={busy||!ready} aria-label={t("Получатель")} value={to} onChange={e=>{editDraft();setTo(e.target.value);setError("")}}>
            <option value="" disabled={rights?.post===false}>{t("Всем в чате")}</option>
            {to&&!members.some(u=>u.id===to)&&<option value={to} disabled>{t("Выберите получателя заново")}</option>}
            {members.filter(u=>u.id!==me.id).map(u=><option key={u.id} value={u.id} disabled={!privateAllowed}>{u.name} · {u.id.slice(-5)}</option>)}
          </select><ChevronDown/></label>
          {to&&<small><LockKeyhole/>{t("Личное сообщение")}</small>}
          {(model||(to&&privateAllowed&&rights?.ai))&&<label className="task-choice">
            <Sparkles/><select disabled={busy||!ready} value={model} aria-label={t("Задание ИИ")} onChange={e=>changeModel(e.target.value)}>
              <option value="">{t("Без задания ИИ")}</option>
              {taskModels.map(target=><option key={target} value={target} disabled={!to||!privateAllowed||!rights?.ai}>{target==="Help"?t("Помощь на ПК"):t("Задание для ")+target}</option>)}
            </select><ChevronDown/>
          </label>}
        </div>}
        {model&&<small className="task-hint">{model==="Help"?t("Только текст. Каждую заявку получатель подтверждает отдельно в приложении для Windows."):t("Передача задания ИИ зависит от разрешений получателя.")}</small>}
        {blocked&&<small className="room-denied" role="status"><LockKeyhole/>{t(blocked)}</small>}
        {file&&<div className="attachment" key={room.id} aria-live="polite"><AttachmentIcon file={file}/><span className="truncate" title={file.name}>{file.name}</span><span>{size(file.size)}</span>{!progress&&<button className="icon" disabled={busy} aria-label={t("Убрать файл")} onClick={removeFile}><X/></button>}</div>}
        {progress&&file&&<FileProgress state={progress} total={file.size} cancel={cancelUpload}/>}
        <div className="editor">
         <input ref={fileInput} type="file" hidden disabled={busy||!filesAllowed} onChange={e=>{
           const chosen=e.target.files?.[0];e.target.value="";
           if(chosen)attach(chosen);
         }}/>
         <button className="icon" title={model==="Help"?t("К заявке на помощь нельзя прикрепить файл."):!filesAllowed?t("Владелец отключил для вас отправку файлов."):file?t("Сначала уберите прикреплённый файл."):model?t("Для задания подойдёт текстовый файл TXT, MD, JSON или CSV в UTF-8 до 32 КиБ."):t("Прикрепить файл до 4 ГиБ")} aria-label={t("Прикрепить файл")} disabled={busy||!!file||!filesAllowed} onClick={()=>fileInput.current?.click()}><Paperclip/></button>
         {!room.isVault&&<button className="icon" title={t("Эмодзи")} aria-label={t("Эмодзи")} disabled={busy||!ready} onClick={()=>open("emoji")}><Smile/></button>}
         <textarea rows={1} ref={box} value={body} title={model==="Help"?t("Опишите, какая помощь нужна."):t("Вставьте текст или скриншот (Ctrl+V)")} placeholder={room.isVault?t("Подпись или заметка…"):model==="Help"?t("Опишите проблему…"):model?t("Опишите задание…"):file?t("Подпись к файлу…"):to?t("Личное сообщение…"):t("Напишите сообщение…")} maxLength={messageLimit-prefix.length} disabled={busy} onPaste={paste} onChange={e=>{editDraft();setText(prefix+e.target.value)}} onKeyDown={e=>{if(e.key==="Enter"&&!e.shiftKey&&!e.nativeEvent.isComposing){e.preventDefault();send()}}}/>
         <button className={room.isVault?"primary save-file":"primary send"} aria-label={room.isVault?t("Сохранить"):t("Отправить")} disabled={!ready||busy||!!blocked||(!text.trim()&&!file)} onClick={send}>{room.isVault?t("Сохранить"):<Send/>}</button>
        </div>
       </div>
     </>}
   </section>
   {dialog&&<Pop title={({create:t("Новый чат"),join:t("Войти по коду"),invite:t("Пригласить в чат"),people:t("Участники чата"),confirm:t("Приглашение в чат"),device:t("Вход на компьютере"),ai:t("ChatGPT и Codex"),classic:t("Личный плагин Classic"),assignment:t("Поручение для ИИ"),manage:t("Настройки чата"),emoji:t("Эмодзи"),editMessage:t("Изменить сообщение"),deleteMessage:t("Удалить сообщение")})[dialog]} close={close}>
     {warning}
     {(dialog==="editMessage"||dialog==="deleteMessage")&&(targetMessage?
       <MessageEditor key={targetMessage.id} message={targetMessage} settings={settings} removing={dialog==="deleteMessage"}
          busy={busy} close={close} save={saveMessage}/>:<p role="status">{t("Сообщение недоступно.")}</p>)}
     {dialog==="emoji"&&room&&!room.isVault&&<EmojiTray emojis={settings?.emojis??[]} choose={addEmoji}/>}
     {dialog==="manage"&&room&&room.ownerId===me.id&&settings?.defaults&&<RoomEditor
       settings={settings} members={members.filter(u=>u.id!==room.ownerId)} busy={busy} close={close}
       save={changes=>run(async()=>{
         const next=await api<{settings:RoomSettings}>("updateRoom",{roomId:room.id,...changes});
         if(active.current===room.id){applySettings(room.id,next.settings);open("")}
       })}
       remove={(version,confirmName)=>run(async()=>{
         const result=await api<{ok:true}>("deleteRoom",{roomId:room.id,version,confirmName});
         if(!result.ok)throw Error("Ошибка сервера");
         forgetRoom(room.id,true);
       })}/>}
     {dialog==="device"&&<Device me={me} report={report}/>}
     {dialog==="assignment"&&assignment&&room?.isVault&&<Assignment doc={assignment} me={me} rooms={chats} done={()=>{setAssigned(assignment.id);close()}}/>}
     {dialog==="ai"&&<div className="stack">
       <p><b>Codex.</b>{t(" В программе для Windows выберите «ChatGPT Classic и Codex», затем «Подключить Codex». Откройте новый диалог в Codex.")}</p>
       <p><b>ChatGPT Classic.</b>{t(" В программе для Windows выберите чат и подключите Classic. Пока панель подключена, она видит ввод в активном окне Classic. Напишите «Отправь Ивану этот файл» и нажмите Enter. Программа отправит файл лично указанному участнику без дополнительного подтверждения. Для отключения нажмите × на панели.")}</p>
       <p><b>{t("Новый ChatGPT для компьютера.")}</b>{t(" Если доступны инструменты сайтов, откройте эту страницу во встроенном браузере и войдите. Для отправки через ИИ подтвердите получателя и содержимое.")}</p>
       <button className="soft" onClick={()=>open("classic")}><Sparkles/>{t("Управление облачным плагином")}</button>
       <p className="example">{t("Для отправки файла до 4 ГиБ сохраните его в папке «Файлы для ИИ». Под файлом нажмите «Поручение для ИИ» и выберите получателя.")}</p>
     </div>}
     {dialog==="classic"&&<ClassicPanel me={me} report={report}/>}
     {dialog==="people"&&!room?.isVault&&members.map(u=><div className="member" key={u.id}><Icon name={u.name} person/><span>{u.name}{me.id===u.id?t(" (вы)"):""}<small>{u.id===room?.ownerId?t("Владелец · "):""}{u.id.slice(-5)}</small></span>
       {u.id!==me.id&&privateAllowed&&<button className="soft" onClick={()=>{editDraft();setTo(u.id);close();box.current?.focus()}}><LockKeyhole/>{t("Лично")}</button>}</div>)}
     {dialog==="invite"&&room&&!room.isVault&&(room.ownerId!==me.id&&!rights?.invite?<p>{t("Владелец чата ограничил это действие.")}</p>:<div className="stack">
      {invitation?<><p>{t("Передайте код участникам. В программе им нужно выбрать «Войти по коду» и проверить название чата «")}{room.name}{t("».")}</p>
       <input className="ticket" value={invitation.code} readOnly aria-label={t("Код чата")} onFocus={e=>e.target.select()}/>
       <small>{t("Действует до ")}{new Date(invitation.expiresAt).toLocaleString(format,{dateStyle:"long",timeStyle:"short"})}.</small>
       <button className="primary" onClick={()=>run(async()=>{try{await navigator.clipboard.writeText(invitation.code);setCopied(true)}catch{throw Error("Выделите и скопируйте код вручную")}})}>{copied?<Check/>:<Clipboard/>}{copied?t("Скопировано"):t("Скопировать код чата")}</button></>:
       <><p>{t("Любой, у кого есть код, сможет войти в чат «")}{room.name}{t("» в течение семи дней. Новый код отменит предыдущее приглашение.")}</p>
       <button className="primary" disabled={busy} onClick={()=>run(async()=>{setInvitation(await api<{code:string,expiresAt:number}>("inviteCode",{roomId:rid}))})}><KeyRound/>{t("Создать код чата")}</button></>}
       {room.ownerId===me.id&&<button className="plain" disabled={busy} onClick={()=>run(async()=>{await api("revoke",{roomId:rid});open("")})}>{t("Отозвать приглашение")}</button>}
     </div>)}
     {["create","join","confirm"].includes(dialog)&&<form className="stack" onSubmit={e=>{e.preventDefault();submitRoom()}}>
       {dialog==="confirm"?<p>{t("Присоединиться к чату ")}<b>{locale==="en"?"“":"«"}{pending?.name}{locale==="en"?"”":"»"}</b>{t("? Участники увидят ваше имя.")}</p>:
       <label>{dialog==="create"?t("Название чата"):t("Код чата")}<input autoFocus required autoComplete="off" spellCheck={false} value={value} onChange={e=>setValue(e.target.value)} maxLength={dialog==="create"?64:512} placeholder={dialog==="create"?t("Например, «Команда проекта»"):"XXXX-XXXX-XXXX-XXXX"}/></label>}
       <button className="primary" disabled={!value.trim()||busy}>{dialog==="create"?t("Создать чат"):dialog==="join"?t("Проверить код"):t("Присоединиться")}</button>
     </form>}
   </Pop>}
  </main>
}
