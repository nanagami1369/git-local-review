// ツールバーの、差分の表示のセレクター（プレビュー / 左右 / 変更後）と「省略」ボタン。

import { registerShortcut } from "./shortcuts.js";


/**
 * 表示のセレクターと省略のボタンを作る。表示が選ばれたら onModeChange(name)、省略が押されたら（Ctrl+M でも）onFoldToggle() を呼ぶ。
 */
export function createDiffDisplayControls({ onModeChange, onFoldToggle }) {
  const options = [...document.querySelectorAll(".view-mode-option")];
  const foldToggle = document.getElementById("fold-toggle");

  for (const option of options) {
    option.dataset.availableTitle = option.title;
    option.addEventListener("click", () => onModeChange(option.dataset.mode));
  }
  foldToggle.addEventListener("click", onFoldToggle);
  const foldShortcut = registerShortcut({ key: "m", ctrl: true, run: onFoldToggle });
  foldToggle.title = `「左右」で、変更のない行を省略する（${foldShortcut}）`;

  return {
    /**
     * 今の表示、表示を使えるか、省略の On / Off を反映する。
     * 今の表示が選択肢にないとき（none）は、どれも選ばれていない見た目にする。今のファイルで使えない表示は押せなくする。
     * 省略は「左右」のときのオプションなので、ほかの表示のときも押せる。
     */
    render({ modeName, canShow, isFolding }) {
      for (const option of options) {
        const available = canShow(option.dataset.mode);
        option.setAttribute("aria-checked", String(option.dataset.mode === modeName));
        option.disabled = !available;
        option.title = available ? option.dataset.availableTitle : `このファイルは「${option.textContent}」で表示できません`;
      }
      foldToggle.setAttribute("aria-pressed", String(isFolding));
    },
  };
}
