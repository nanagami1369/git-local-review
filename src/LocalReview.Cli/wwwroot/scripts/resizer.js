/**
 * ハンドルのドラッグで幅を変えられるようにする。ドラッグ中はポインターの x 座標で onMove を呼ぶ。
 * ダブルクリックで onReset を呼ぶ（デフォルトに戻す）。
 */
export function makeResizable(handle, onMove, onReset) {
  handle.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) { return; }
    event.preventDefault();
    handle.setPointerCapture(event.pointerId);
    handle.classList.add("is-dragging");
    document.body.classList.add("is-resizing");
  });
  handle.addEventListener("pointermove", (event) => {
    if (!handle.hasPointerCapture(event.pointerId)) { return; }
    onMove(event.clientX);
  });
  const finish = (event) => {
    if (!handle.hasPointerCapture(event.pointerId)) { return; }
    handle.releasePointerCapture(event.pointerId);
    handle.classList.remove("is-dragging");
    document.body.classList.remove("is-resizing");
  };
  handle.addEventListener("pointerup", finish);
  handle.addEventListener("pointercancel", finish);
  handle.addEventListener("dblclick", onReset);
}
