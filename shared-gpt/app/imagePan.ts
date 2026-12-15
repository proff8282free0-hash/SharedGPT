// Bind only while the full-size view is open. Leave wheel, scrollbars and
// native touch scrolling alone. Pointer capture keeps a drag outside the image.
export function bindImagePan(frame: HTMLElement) {
  const canvas = frame.querySelector("canvas");
  if (!canvas) return;
  const controller = new AbortController();
  const options = { signal: controller.signal };
  let drag: { id: number; x: number; y: number } | undefined;

  function release(event?: PointerEvent) {
    if (!drag || (event && event.pointerId !== drag.id)) return;
    const { id } = drag;
    drag = undefined;
    delete frame.dataset.dragging;
    if (frame.hasPointerCapture(id)) frame.releasePointerCapture(id);
  }
  function measure() {
    const overflow = frame.scrollWidth > frame.clientWidth || frame.scrollHeight > frame.clientHeight;
    if (!overflow || canvas?.hidden) {
      release();
      delete frame.dataset.pannable;
    } else {
      frame.dataset.pannable = "true";
    }
  }
  function scroll(x: number, y: number) {
    frame.scrollLeft = Math.min(frame.scrollWidth - frame.clientWidth, Math.max(0, frame.scrollLeft + x));
    frame.scrollTop = Math.min(frame.scrollHeight - frame.clientHeight, Math.max(0, frame.scrollTop + y));
  }
  frame.addEventListener("pointerdown", event => {
    if (!frame.dataset.pannable || drag || event.target !== canvas || event.pointerType !== "mouse" ||
        event.button !== 0 || !event.isPrimary) return;
    frame.setPointerCapture(event.pointerId);
    drag = { id: event.pointerId, x: event.clientX, y: event.clientY };
    frame.dataset.dragging = "true";
    frame.focus({ preventScroll: true });
    event.preventDefault();
  }, options);
  frame.addEventListener("pointermove", event => {
    if (event.pointerId !== drag?.id) return;
    if (!(event.buttons & 1)) { release(event); return; }
    scroll(drag.x - event.clientX, drag.y - event.clientY);
    drag.x = event.clientX;
    drag.y = event.clientY;
  }, options);
  frame.addEventListener("pointerup", release, options);
  frame.addEventListener("pointercancel", release, options);
  frame.addEventListener("lostpointercapture", release, options);
  frame.addEventListener("keydown", event => {
    if (!frame.dataset.pannable || event.altKey || event.metaKey || event.ctrlKey) return;
    const step = event.shiftKey ? 150 : 48;
    switch (event.key) {
      case "ArrowLeft": scroll(-step, 0); break;
      case "ArrowRight": scroll(step, 0); break;
      case "ArrowUp": scroll(0, -step); break;
      case "ArrowDown": scroll(0, step); break;
      case "Home": scroll(-frame.scrollWidth, -frame.scrollHeight); break;
      case "End": scroll(frame.scrollWidth, frame.scrollHeight); break;
      default: return;
    }
    event.preventDefault();
  }, options);
  window.addEventListener("blur", () => release(), options);
  const observer = new ResizeObserver(measure);
  observer.observe(frame);
  observer.observe(canvas);
  measure();
  frame.focus({ preventScroll: true });
  return () => {
    controller.abort();
    observer.disconnect();
    release();
    delete frame.dataset.pannable;
    frame.scrollTop = frame.scrollLeft = 0;
  };
}
