// トリガーのボタンで開閉するポップオーバーと、その中の選択肢。開けるのは同時に1つだけ。

import { createLabelChips } from "./point-view.js";

/** 作ったポップオーバー。1つを開くとほかを閉じる。 */
const popovers = [];

/** 開いているポップオーバーをすべて閉じる。 */
export function closeAllPopovers() {
  popovers.forEach((entry) => entry.close());
}

/** trigger のクリックで popover を開閉する。開いたら onOpen を呼ぶ。Escape で閉じてトリガーに戻る。 */
export function createPopover(trigger, popover, onOpen) {
  const entry = {
    open() {
      closeAllPopovers();
      popover.hidden = false;
      onOpen();
    },
    close() { popover.hidden = true; },
    isOpen: () => !popover.hidden,
    contains: (target) => popover.contains(target) || trigger.contains(target),
  };
  trigger.addEventListener("click", () => (popover.hidden ? entry.open() : entry.close()));
  popover.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      entry.close();
      trigger.focus();
    }
  });
  popovers.push(entry);
  return entry;
}

document.addEventListener("mousedown", (event) => {
  popovers.filter((entry) => !entry.contains(event.target)).forEach((entry) => entry.close());
});

/** ポップオーバーの選択肢。クリックか Enter で onChoose を呼ぶ。 */
export function createOption({ title, meta, labels, chips, disabled, current, onChoose }) {
  const li = document.createElement("li");
  li.className = "picker-option";
  li.setAttribute("role", "option");
  li.tabIndex = disabled ? -1 : 0;
  if (current) { li.classList.add("is-current"); }
  if (disabled) {
    li.classList.add("is-disabled");
    li.setAttribute("aria-disabled", "true");
  }
  const titleRow = document.createElement("span");
  titleRow.className = "picker-option-title";
  const name = document.createElement("span");
  name.className = "picker-option-name";
  name.textContent = title;
  titleRow.append(name, createLabelChips(labels));
  for (const chip of chips ?? []) {
    const badge = document.createElement("span");
    badge.className = "picker-badge";
    badge.textContent = chip;
    titleRow.append(badge);
  }
  li.append(titleRow);
  if (meta) {
    const metaRow = document.createElement("span");
    metaRow.className = "picker-option-meta";
    metaRow.textContent = meta;
    li.append(metaRow);
  }
  if (!disabled) {
    li.addEventListener("click", onChoose);
    li.addEventListener("keydown", (event) => {
      if (event.key === "Enter") { onChoose(); }
    });
  }
  return li;
}

/** 選択肢の間に挟む説明の行。 */
export function createNote(text) {
  const li = document.createElement("li");
  li.className = "picker-note";
  li.textContent = text;
  return li;
}
