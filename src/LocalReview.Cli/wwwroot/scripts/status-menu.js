// ファイル一覧の行のステータスマーカーと、ステータスを選ぶメニュー。メニューは全行で1つを共有する。

import { closeAllPopovers } from "./popover.js";
import { STATUSES, statusInfo } from "./statuses.js";

/** マーカーからポインターが離れてから、メニューを閉じるまでの時間（ミリ秒）。メニューへ移る間に閉じないため。 */
const CLOSE_DELAY = 250;

/**
 * ステータスのメニューを作る。選ばれたら onChoose(path, status) を呼ぶ（Promise を返せば、終わってからマーカーにフォーカスを戻す）。
 * scrollContainer がスクロールしたら閉じる。
 */
export function createStatusMenu({ onChoose, scrollContainer }) {
  const menu = document.getElementById("status-menu");
  let owner = null;
  let closeTimer = 0;

  const close = () => {
    clearTimeout(closeTimer);
    menu.hidden = true;
    owner = null;
  };

  const scheduleClose = () => {
    clearTimeout(closeTimer);
    closeTimer = setTimeout(() => {
      if (!menu.contains(document.activeElement)) { close(); }
    }, CLOSE_DELAY);
  };

  /**
   * メニューをステータスマーカーのすぐ右（ファイル一覧の外の差分側）に、行の高さをそろえて置く。
   * ファイルツリーを隠さないため。下に入りきらなければ上へずらす。
   */
  const place = (trigger) => {
    const anchor = trigger.getBoundingClientRect();
    const top = Math.min(anchor.top - 5, window.innerHeight - menu.offsetHeight - 8);
    menu.style.left = `${anchor.right}px`;
    menu.style.top = `${Math.max(8, top)}px`;
  };

  const choose = async (path, status) => {
    const hadFocus = menu.contains(document.activeElement);
    close();
    await onChoose(path, status);
    if (hadFocus) {
      document.querySelector(`.status-trigger[data-path="${CSS.escape(path)}"]`)?.focus();
    }
  };

  const open = (trigger, moveFocus) => {
    clearTimeout(closeTimer);
    if (owner !== trigger || menu.hidden) {
      closeAllPopovers();
      owner = trigger;
      const path = trigger.dataset.path;
      const current = trigger.dataset.status;
      menu.replaceChildren(...STATUSES.map((status) => {
        const item = document.createElement("button");
        item.type = "button";
        item.className = `status-menu-item ${status.css}`;
        item.setAttribute("role", "menuitemradio");
        item.setAttribute("aria-checked", String(status.value === current));
        if (status.value === current) { item.classList.add("is-current"); }
        const mark = document.createElement("span");
        mark.className = "status-menu-mark";
        mark.textContent = status.mark;
        const name = document.createElement("span");
        name.textContent = status.value;
        item.append(mark, name);
        item.addEventListener("click", () => choose(path, status.value));
        return item;
      }));
      menu.hidden = false;
      place(trigger);
    }
    if (moveFocus) {
      (menu.querySelector(".is-current") ?? menu.firstElementChild).focus();
    }
  };

  menu.addEventListener("mouseenter", () => clearTimeout(closeTimer));
  menu.addEventListener("mouseleave", scheduleClose);
  menu.addEventListener("keydown", (event) => {
    const items = [...menu.querySelectorAll(".status-menu-item")];
    const index = items.indexOf(document.activeElement);
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const step = event.key === "ArrowDown" ? 1 : -1;
      items[(index + step + items.length) % items.length].focus();
    } else if (event.key === "Escape" || event.key === "Tab") {
      event.preventDefault();
      const previousOwner = owner;
      close();
      previousOwner?.focus();
    }
  });
  document.addEventListener("mousedown", (event) => {
    if (!menu.hidden && !menu.contains(event.target) && event.target !== owner) { close(); }
  });
  scrollContainer.addEventListener("scroll", close);
  window.addEventListener("resize", close);

  return {
    /** ファイル一覧の行に置く、ステータスの表示と切り替えの入口。ホバーかクリックでメニューを開く。読み取り専用なら押せない。 */
    createTrigger(path, status, isReadOnly) {
      const info = statusInfo(status);
      const trigger = document.createElement("button");
      trigger.type = "button";
      trigger.className = `status-trigger ${info.css}`;
      trigger.dataset.path = path;
      trigger.dataset.status = info.value;
      trigger.textContent = info.mark;
      trigger.title = info.value;
      trigger.setAttribute("aria-label", `ステータス: ${info.value}`);
      trigger.setAttribute("aria-haspopup", "menu");
      if (isReadOnly) {
        trigger.disabled = true;
        return trigger;
      }
      trigger.addEventListener("mouseenter", () => open(trigger, false));
      trigger.addEventListener("mouseleave", scheduleClose);
      trigger.addEventListener("click", () => open(trigger, true));
      return trigger;
    },
  };
}
