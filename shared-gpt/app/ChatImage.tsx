"use client";

import { useEffect, useId, useRef, useState } from "react";
import { Expand, ImageOff, Move, Shrink, X, ZoomIn } from "lucide-react";
import { fetchPng, ImageSessionExpired, queuePreview, type PictureFile } from "./chatImages";
import { bindImagePan } from "./imagePan";
import { useLanguage } from "./Language";

type Props = { file: PictureFile; viewer: string; expire: () => void };

function Pixels({ file: { id, name, size }, viewer, expire, full = false }: Props & { full?: boolean }) {
  const { t } = useLanguage();
  const canvas = useRef<HTMLCanvasElement>(null);
  const [state, setState] = useState<"loading" | "ready" | "failed">("loading");
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    const element = canvas.current!;
    const render = async () => {
      const timeout = setTimeout(() => {
        if (!signal.aborted) { controller.abort(); setState("failed"); }
      }, 30000);
      try {
        const { blob, width, height } = await fetchPng({ id, name, size }, viewer, signal);
        signal.throwIfAborted();
        const scale = full ? 1 : Math.min(1, 720 / width, 460 / height);
        const bitmap = await createImageBitmap(blob, {
          resizeWidth: Math.max(1, Math.round(width * scale)),
          resizeHeight: Math.max(1, Math.round(height * scale)),
          resizeQuality: "high"
        });
        try {
          signal.throwIfAborted();
          element.width = bitmap.width;
          element.height = bitmap.height;
          const context = element.getContext("2d");
          if (!context) throw Error("Canvas");
          context.drawImage(bitmap, 0, 0);
          setState("ready");
        } finally { bitmap.close(); }
      } catch (error) {
        if (signal.aborted) return;
        if (error instanceof ImageSessionExpired) expire();
        else setState("failed");
      } finally { clearTimeout(timeout); }
    };
    if (full) void render();
    else void queuePreview(signal, render);
    return () => {
      controller.abort();
      element.width = element.height = 0;
    };
  }, [id, name, size, viewer, expire, full]);

  return <>
    <canvas ref={canvas} hidden={state !== "ready"} aria-label={name} role="img"/>
    {state === "loading" && <span className="image-state">{t("Загружаем изображение…")}</span>}
    {state === "failed" && <span className="image-state"><ImageOff/>{t("Просмотр недоступен")}</span>}
  </>;
}

function Viewer({ close, ...props }: Props & { close: () => void }) {
  const { t } = useLanguage();
  const dialog = useRef<HTMLDialogElement>(null);
  const frame = useRef<HTMLDivElement>(null);
  const hint = useId();
  const [actual, setActual] = useState(false);
  useEffect(() => {
    const current = dialog.current!;
    current.showModal();
    return () => current.close();
  }, []);
  useEffect(() => {
    if (actual && frame.current) return bindImagePan(frame.current);
  }, [actual]);
  const mode = actual ? t("Вписать в окно") : t("Исходный размер");
  return <dialog ref={dialog} className="image-viewer" aria-label={t("Просмотр изображения")}
    onCancel={e => { e.preventDefault(); close(); }} onClick={e => { if (e.target === e.currentTarget) close(); }}>
    <header>
      <b className="truncate" title={props.file.name}>{props.file.name}</b>
      <button className="image-mode" aria-label={mode} title={mode} onClick={() => setActual(!actual)}>
        {actual ? <Shrink/> : <Expand/>}
        <span>{mode}</span>
      </button>
      <button className="icon" aria-label={t("Закрыть")} onClick={close}><X/></button>
    </header>
    <div className={actual ? "image-frame actual" : "image-frame"} tabIndex={0} role="region"
      aria-label={props.file.name} aria-describedby={actual ? hint : undefined} ref={frame}>
      <Pixels {...props} full/>
    </div>
    {actual && <small id={hint} className="pan-tip"><Move aria-hidden="true"/>
      {t("Удерживайте левую кнопку мыши и тяните снимок или используйте стрелки на клавиатуре.")}
    </small>}
  </dialog>;
}

export function ChatImage(props: Props) {
  const { t } = useLanguage();
  const frame = useRef<HTMLDivElement>(null);
  const [visible, setVisible] = useState(false);
  const [open, setOpen] = useState(false);
  useEffect(() => {
    let intersects = false;
    function hide() { setOpen(false); setVisible(false); }
    function sync() {
      if (document.hidden) hide();
      else setVisible(intersects);
    }
    const observer = typeof IntersectionObserver === "function"
      ? new IntersectionObserver(([entry]) => { intersects = entry.isIntersecting; sync(); })
      : undefined;
    observer?.observe(frame.current!);
    document.addEventListener("visibilitychange", sync);
    window.addEventListener("pagehide", hide);
    window.addEventListener("pageshow", sync);
    return () => {
      observer?.disconnect();
      document.removeEventListener("visibilitychange", sync);
      window.removeEventListener("pagehide", hide);
      window.removeEventListener("pageshow", sync);
    };
  }, []);

  return <div ref={frame} className="message-image">
    <button onClick={() => setOpen(true)} aria-label={t("Открыть изображение ") + props.file.name}>
      {visible && <Pixels {...props}/>}
      <ZoomIn aria-hidden="true"/>
    </button>
    {open && <Viewer {...props} close={() => setOpen(false)}/>}
  </div>;
}
