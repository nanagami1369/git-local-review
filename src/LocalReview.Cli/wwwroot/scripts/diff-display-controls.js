// ツールバーの、差分の表示のセレクター（左右 / 変更後 / プレビュー）と「省略」ボタン。

import { registerShortcut } from "./shortcuts.js";

/**
 * 表示のセレクターと省略のボタンを作る。表示が選ばれたら onModeChange(name)、省略が押されたら（Ctrl+M でも）onFoldToggle() を呼ぶ。
 */
export function createDiffDisplayControls({ onModeChange, onFoldToggle }) {
  const options = [...document.querySelectorAll(".view-mode-option")];
  const foldToggle = document.getElementById("fold-toggle");

  for (const option of options) {
    option.addEventListener("click", () => onModeChange(option.dataset.mode));
  }
  foldToggle.addEventListener("click", onFoldToggle);
  const foldShortcut = registerShortcut({ key: "m", ctrl: true, run: onFoldToggle });
  foldToggle.title = `変更のない行を省略する（${foldShortcut}）`;

  return {
    /** 選んでいる表示、省略の On / Off、省略が効くかを反映する。省略が効かない表示では、省略のボタンを押せなくする。 */
    render({ modeName, isFolding, canFold }) {
      for (const option of options) {
        option.setAttribute("aria-checked", String(option.dataset.mode === modeName));
      }
      foldToggle.setAttribute("aria-pressed", String(isFolding));
      foldToggle.disabled = !canFold;
    },
  };
}
