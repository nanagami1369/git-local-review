// 変更の位置（差分の右端の帯）。差分ビューの内容から、削除と追加の行の位置を印で示す。

/** 帯の印の最小の高さ（px）。長いファイルの1行だけの変更でも見えるようにする。VS Code の差分エディターに合わせる。 */
const CHANGE_MARK_MIN_HEIGHT = 4;

/**
 * 差分の行から、変更前の削除と変更後の追加が続いている範囲を集める。
 * 位置は差分ビューのスクロール内容の先頭からの px。
 */
function collectChangeRuns(view) {
  const origin = view.getBoundingClientRect().top - view.scrollTop;
  const runs = [];
  const open = { deleted: null, added: null };
  for (const row of view.querySelectorAll("tbody > tr")) {
    const changed = {
      deleted: row.querySelector(".code-cell.is-deleted") !== null,
      added: row.querySelector(".code-cell.is-added") !== null,
    };
    for (const kind of ["deleted", "added"]) {
      if (!changed[kind]) {
        open[kind] = null;
      } else if (open[kind]) {
        open[kind].last = row;
      } else {
        open[kind] = { kind, first: row, last: row };
        runs.push(open[kind]);
      }
    }
  }
  return runs.map((run) => ({
    kind: run.kind,
    top: run.first.getBoundingClientRect().top - origin,
    bottom: run.last.getBoundingClientRect().bottom - origin,
  }));
}

/**
 * 差分ビュー（view）の右端の帯（map）を作る。帯のクリックとドラッグで、その位置へスクロールする。
 * 今見えている範囲も帯に重ね、スクロールと大きさの変化に追従させる。
 */
export function createChangeMap(view, map) {
  const updateViewport = () => {
    const viewport = map.querySelector(".change-map-viewport");
    if (!viewport) { return; }
    viewport.style.top = `${(view.scrollTop / view.scrollHeight) * 100}%`;
    viewport.style.height = `${(view.clientHeight / view.scrollHeight) * 100}%`;
  };

  /** 帯の縦の位置に当たる場所が、差分ビューの真ん中に来るようにスクロールする。 */
  const scrollToPosition = (clientY) => {
    const rect = map.getBoundingClientRect();
    const ratio = Math.min(1, Math.max(0, (clientY - rect.top) / rect.height));
    view.scrollTop = ratio * view.scrollHeight - view.clientHeight / 2;
  };

  map.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) { return; }
    event.preventDefault();
    map.setPointerCapture(event.pointerId);
    scrollToPosition(event.clientY);
  });
  map.addEventListener("pointermove", (event) => {
    if (!map.hasPointerCapture(event.pointerId)) { return; }
    scrollToPosition(event.clientY);
  });
  const release = (event) => {
    if (map.hasPointerCapture(event.pointerId)) { map.releasePointerCapture(event.pointerId); }
  };
  map.addEventListener("pointerup", release);
  map.addEventListener("pointercancel", release);
  view.addEventListener("scroll", updateViewport, { passive: true });
  new ResizeObserver(updateViewport).observe(view);

  return {
    /** 差分ビューの内容に合わせて印を描き直す。visible が false か、差分の行がなければ帯を隠す。 */
    render(visible) {
      if (!visible || !view.querySelector("tr.diff-row")) {
        map.hidden = true;
        map.replaceChildren();
        return;
      }
      map.hidden = false;
      const contentHeight = view.scrollHeight;
      const fragment = document.createDocumentFragment();
      for (const run of collectChangeRuns(view)) {
        const mark = document.createElement("div");
        mark.className = `change-map-mark is-${run.kind}`;
        // 最小の高さに広げたときも、変更行の真ん中に印の真ん中を合わせる。帯の上下にははみ出させない。
        const center = ((run.top + run.bottom) / 2 / contentHeight) * 100;
        const height = `max(${CHANGE_MARK_MIN_HEIGHT}px, ${((run.bottom - run.top) / contentHeight) * 100}%)`;
        mark.style.top = `clamp(0px, calc(${center}% - ${height} / 2), calc(100% - ${height}))`;
        mark.style.height = height;
        fragment.append(mark);
      }
      const viewport = document.createElement("div");
      viewport.className = "change-map-viewport";
      fragment.append(viewport);
      map.replaceChildren(fragment);
      updateViewport();
    },
  };
}
